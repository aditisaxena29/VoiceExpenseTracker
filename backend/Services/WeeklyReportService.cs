using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Hangfire;
using Npgsql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface IWeeklyReportService
{
    Task<WeeklyReportSummary> GenerateAndSendForUserAsync(
        Guid userId,
        bool sendNotifications = true,
        CancellationToken ct = default);

    Task RunScheduledWeeklyDigestsAsync();

    Task SendScheduledDigestForUserAsync(Guid userId);

    Task<IReadOnlyList<WeeklyReportRecord>> GetRecentReportsForUserAsync(
        Guid userId,
        int limit = 10,
        CancellationToken ct = default);
}

public sealed class WeeklyReportService : IWeeklyReportService
{
    private static readonly HashSet<HttpStatusCode> TransientCodes =
    [
        HttpStatusCode.TooManyRequests,
        HttpStatusCode.InternalServerError,
        HttpStatusCode.BadGateway,
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.GatewayTimeout
    ];

    private static readonly Regex MarkdownBoldRegex = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);

    private readonly HttpClient _geminiHttp;
    private readonly IDbConnectionFactory _db;
    private readonly ITelegramBotClient _telegram;
    private readonly IBackgroundJobClient _jobs;
    private readonly IConfiguration _config;
    private readonly ILogger<WeeklyReportService> _logger;
    private readonly string[] _models;

    public WeeklyReportService(
        HttpClient geminiHttp,
        IDbConnectionFactory db,
        ITelegramBotClient telegram,
        IBackgroundJobClient jobs,
        IConfiguration config,
        ILogger<WeeklyReportService> logger)
    {
        _geminiHttp = geminiHttp;
        _db = db;
        _telegram = telegram;
        _jobs = jobs;
        _config = config;
        _logger = logger;

        var primary = config["Gemini:Model"] ?? "gemini-3.5-flash-lite";
        _models = new[] { primary, "gemini-3.1-flash-lite", "gemini-3.6-flash" }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task RunScheduledWeeklyDigestsAsync()
    {
        _logger.LogInformation("Hangfire recurring job 'weekly-digest' started.");

        await using var conn = await _db.OpenAppConnectionAsync();
        var userIds = (await conn.QueryAsync<Guid>(
            """
            SELECT id
            FROM public.users
            WHERE weekly_digest_enabled = TRUE
              AND telegram_chat_id IS NOT NULL
            ORDER BY created_at ASC;
            """)).ToList();

        if (userIds.Count == 0)
        {
            _logger.LogInformation("No opted-in Telegram users found for weekly digest.");
            return;
        }

        // One Hangfire job per user, staggered by 2s so one failure never blocks others
        for (var i = 0; i < userIds.Count; i++)
        {
            var userId = userIds[i];
            if (i == 0)
            {
                _jobs.Enqueue<IWeeklyReportService>(svc => svc.SendScheduledDigestForUserAsync(userId));
            }
            else
            {
                _jobs.Schedule<IWeeklyReportService>(
                    svc => svc.SendScheduledDigestForUserAsync(userId),
                    TimeSpan.FromSeconds(i * 2));
            }
        }

        _logger.LogInformation("Dispatched {Count} per-user weekly digest job(s).", userIds.Count);
    }

    public async Task SendScheduledDigestForUserAsync(Guid userId)
    {
        await using var conn = await _db.OpenAppConnectionAsync();
        var row = await conn.QuerySingleOrDefaultAsync<(bool WeeklyDigestEnabled, long? TelegramChatId)>(
            """
            SELECT weekly_digest_enabled, telegram_chat_id
            FROM public.users
            WHERE id = @UserId;
            """,
            new { UserId = userId });

        if (!row.WeeklyDigestEnabled || row.TelegramChatId is null)
        {
            _logger.LogInformation("Skipping scheduled weekly digest for user {UserId} (disabled or unlinked).", userId);
            return;
        }

        var report = await GenerateAndSendForUserAsync(userId, sendNotifications: true, CancellationToken.None);
        _logger.LogInformation(
            "Scheduled weekly digest finished for user {UserId}: ReportId={ReportId}, TotalSpent={Total}, TelegramSent={TelegramSent}",
            userId, report.ReportId, report.TotalSpent, report.TelegramSent);
    }

    public async Task<WeeklyReportSummary> GenerateAndSendForUserAsync(
        Guid userId,
        bool sendNotifications = true,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE id = @UserId;",
            new { UserId = userId })
            ?? throw new UnauthorizedAccessException("User profile not found for authenticated account.");

        var tz = ResolveTimeZone(user.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var weekEnd = DateOnly.FromDateTime(localNow.DateTime);
        var weekStart = weekEnd.AddDays(-6);

        var rangeStartLocal = weekStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var rangeEndLocal = weekEnd.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var rangeStartUtc = new DateTimeOffset(rangeStartLocal, tz.GetUtcOffset(rangeStartLocal)).ToUniversalTime();
        var rangeEndUtc = new DateTimeOffset(rangeEndLocal, tz.GetUtcOffset(rangeEndLocal)).ToUniversalTime();

        // 1. Deterministic 7-day bucket totals
        var bucketRows = (await conn.QueryAsync<(string Bucket, decimal Total)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, StartUtc = rangeStartUtc, EndUtc = rangeEndUtc })).ToList();

        var bucketMap = bucketRows.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        var needsSpent = Math.Round(bucketMap.GetValueOrDefault("needs", 0m), 2, MidpointRounding.AwayFromZero);
        var wantsSpent = Math.Round(bucketMap.GetValueOrDefault("wants", 0m), 2, MidpointRounding.AwayFromZero);
        var investSpent = Math.Round(bucketMap.GetValueOrDefault("invest", 0m), 2, MidpointRounding.AwayFromZero);
        var totalSpent = needsSpent + wantsSpent + investSpent;

        // 2. Top spending categories
        var topCategories = (await conn.QueryAsync<CategorySpendRow>(
            """
            SELECT category, bucket, COALESCE(SUM(amount), 0) AS total, COUNT(*)::int AS tx_count
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY category, bucket
            ORDER BY total DESC
            LIMIT 6;
            """,
            new { UserId = user.Id, StartUtc = rangeStartUtc, EndUtc = rangeEndUtc })).ToList();

        // 3. Active habit totals & deterministic completion %
        var habits = (await conn.QueryAsync<HabitWeeklyRow>(
            """
            SELECT
                h.name AS habit_name,
                h.unit,
                h.target_value,
                h.cadence,
                COALESCE(SUM(hl.value), 0) AS total_value,
                COUNT(DISTINCT hl.logged_date)::int AS days_logged
            FROM public.habits h
            LEFT JOIN public.habit_logs hl
              ON hl.habit_id = h.id
             AND hl.user_id = @UserId
             AND hl.logged_date >= @WeekStart
             AND hl.logged_date <= @WeekEnd
            WHERE h.user_id = @UserId
              AND h.is_active = TRUE
            GROUP BY h.id, h.name, h.unit, h.target_value, h.cadence
            ORDER BY total_value DESC, h.name ASC;
            """,
            new
            {
                UserId = user.Id,
                WeekStart = weekStart.ToDateTime(TimeOnly.MinValue),
                WeekEnd = weekEnd.ToDateTime(TimeOnly.MinValue)
            })).ToList();

        var habitCompletionPct = ComputeHabitCompletionPct(habits);

        // 4. Budget profile context for AI reflection
        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        // 5. Generate concise coaching reflection from exact stats
        var summaryMarkdown = await GenerateSummaryMarkdownAsync(
            weekStart, weekEnd, totalSpent, needsSpent, wantsSpent, investSpent,
            habitCompletionPct, profile, topCategories, habits, user.Currency, ct);

        // 6. Save idempotently to public.weekly_reports (matches uq_user_week_report)
        var reportId = await UpsertWeeklyReportAsync(
            conn, user.Id, weekStart, weekEnd, totalSpent, needsSpent, wantsSpent,
            investSpent, habitCompletionPct, summaryMarkdown, ct);

        // 7. Deliver strictly via Telegram
        var telegramSent = false;
        string? deliveredVia = null;

        if (sendNotifications && user.TelegramChatId is not null)
        {
            var webBaseUrl = _config["App:WebBaseUrl"]?.Trim().TrimEnd('/');
            var telegramMsg = BuildTelegramDigestHtml(
                weekStart, weekEnd, totalSpent, needsSpent, wantsSpent, investSpent,
                habitCompletionPct, topCategories, habits, summaryMarkdown, user.Currency, webBaseUrl);

            var sendResult = await _telegram.SendMessageDetailedAsync(
                user.TelegramChatId.Value,
                telegramMsg,
                replyToMessageId: null,
                ct);

            if (sendResult.Success)
            {
                telegramSent = true;
                deliveredVia = "telegram";

                try
                {
                    await conn.ExecuteAsync(
                        """
                        UPDATE public.weekly_reports
                        SET delivered_via = @DeliveredVia,
                            sent_at = NOW()
                        WHERE id = @Id AND user_id = @UserId;
                        """,
                        new { Id = reportId, UserId = user.Id, DeliveredVia = deliveredVia });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not update delivered_via/sent_at on public.weekly_reports.");
                }
            }
            else if (sendResult.IsBlockedByUser)
            {
                _logger.LogWarning(
                    "User {UserId} blocked the Telegram bot (403); disabling weekly_digest_enabled.",
                    user.Id);
                await conn.ExecuteAsync(
                    """
                    UPDATE public.users
                    SET weekly_digest_enabled = FALSE,
                        updated_at = NOW()
                    WHERE id = @UserId;
                    """,
                    new { UserId = user.Id });
            }
            else
            {
                _logger.LogWarning(
                    "Weekly report {ReportId} saved for user {UserId}, but Telegram delivery failed ({StatusCode}).",
                    reportId, user.Id, sendResult.StatusCode);
            }
        }

        // Keep EmailSent/EmailError fields populated as false/null for WeeklyReportModels compatibility
        return new WeeklyReportSummary(
            ReportId: reportId,
            WeekStart: weekStart,
            WeekEnd: weekEnd,
            TotalSpent: totalSpent,
            NeedsSpent: needsSpent,
            WantsSpent: wantsSpent,
            InvestSpent: investSpent,
            HabitCompletionPct: habitCompletionPct,
            SummaryMarkdown: summaryMarkdown,
            EmailSent: false,
            TelegramSent: telegramSent,
            DeliveredVia: deliveredVia,
            EmailError: null,
            TopCategories: topCategories,
            Habits: habits);
    }

    public async Task<IReadOnlyList<WeeklyReportRecord>> GetRecentReportsForUserAsync(
        Guid userId,
        int limit = 10,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);

        var rows = await conn.QueryAsync<WeeklyReportRecord>(
            """
            SELECT id, user_id,
                   week_start::timestamp AS week_start,
                   week_end::timestamp AS week_end,
                   total_spent, needs_spent, wants_spent, invest_spent,
                   habit_completion_pct, summary_markdown,
                   delivered_via, sent_at, created_at
            FROM public.weekly_reports
            WHERE user_id = @UserId
            ORDER BY week_start DESC, created_at DESC
            LIMIT @Limit;
            """,
            new { UserId = userId, Limit = Math.Clamp(limit, 1, 52) });

        return rows.ToList();
    }

    private static decimal ComputeHabitCompletionPct(IReadOnlyList<HabitWeeklyRow> habits)
    {
        if (habits.Count == 0)
            return 0m;

        var scores = new List<decimal>(habits.Count);
        foreach (var h in habits)
        {
            decimal ratio;
            if (h.TargetValue is > 0m)
            {
                var weeklyTarget = string.Equals(h.Cadence, "weekly", StringComparison.OrdinalIgnoreCase)
                    ? h.TargetValue.Value
                    : h.TargetValue.Value * 7m;
                ratio = Math.Min(1m, h.TotalValue / weeklyTarget);
            }
            else
            {
                ratio = Math.Min(1m, h.DaysLogged / 7m);
            }

            scores.Add(ratio);
        }

        return Math.Round(scores.Average() * 100m, 1, MidpointRounding.AwayFromZero);
    }

    private static async Task<Guid> UpsertWeeklyReportAsync(
        NpgsqlConnection conn,
        Guid userId,
        DateOnly weekStart,
        DateOnly weekEnd,
        decimal totalSpent,
        decimal needsSpent,
        decimal wantsSpent,
        decimal investSpent,
        decimal habitCompletionPct,
        string summaryMarkdown,
        CancellationToken ct)
    {
        var cmd = new CommandDefinition(
            """
            INSERT INTO public.weekly_reports
                (user_id, week_start, week_end, total_spent, needs_spent, wants_spent, invest_spent, habit_completion_pct, summary_markdown)
            VALUES
                (@UserId, @WeekStart, @WeekEnd, @TotalSpent, @NeedsSpent, @WantsSpent, @InvestSpent, @HabitCompletionPct, @SummaryMarkdown)
            ON CONFLICT (user_id, week_start) DO UPDATE
            SET week_end = EXCLUDED.week_end,
                total_spent = EXCLUDED.total_spent,
                needs_spent = EXCLUDED.needs_spent,
                wants_spent = EXCLUDED.wants_spent,
                invest_spent = EXCLUDED.invest_spent,
                habit_completion_pct = EXCLUDED.habit_completion_pct,
                summary_markdown = EXCLUDED.summary_markdown
            RETURNING id;
            """,
            new
            {
                UserId = userId,
                WeekStart = weekStart.ToDateTime(TimeOnly.MinValue),
                WeekEnd = weekEnd.ToDateTime(TimeOnly.MinValue),
                TotalSpent = totalSpent,
                NeedsSpent = needsSpent,
                WantsSpent = wantsSpent,
                InvestSpent = investSpent,
                HabitCompletionPct = habitCompletionPct,
                SummaryMarkdown = summaryMarkdown
            },
            cancellationToken: ct);

        return await conn.ExecuteScalarAsync<Guid>(cmd);
    }

    private async Task<string> GenerateSummaryMarkdownAsync(
        DateOnly weekStart,
        DateOnly weekEnd,
        decimal totalSpent,
        decimal needsSpent,
        decimal wantsSpent,
        decimal investSpent,
        decimal habitCompletionPct,
        BudgetProfileRecord? profile,
        IReadOnlyList<CategorySpendRow> topCategories,
        IReadOnlyList<HabitWeeklyRow> habits,
        string currency,
        CancellationToken ct)
    {
        var targetSplit = profile is null
            ? "50/30/20"
            : $"{profile.NeedsPct}/{profile.WantsPct}/{profile.InvestPct}";

        var statsJson = JsonSerializer.Serialize(new
        {
            window = $"{weekStart:yyyy-MM-dd} to {weekEnd:yyyy-MM-dd}",
            currency,
            monthlyIncome = profile?.MonthlyIncome,
            targetSplit,
            totalSpent,
            needsSpent,
            wantsSpent,
            investSpent,
            habitCompletionPct,
            topCategories,
            habits
        });

        var currencyNote = string.Equals(currency?.Trim(), "INR", StringComparison.OrdinalIgnoreCase)
            ? "Format INR amounts with ₹."
            : $"Format monetary amounts in {currency?.Trim() ?? "INR"}.";

        var systemPrompt = $"""
            You write a crisp, practical weekly personal finance and habit coaching summary.
            Rules:
            - Output 4 to 5 concise bullet points in plain Markdown (using '- ' bullets and **bold** for key figures).
            - Use ONLY the exact numbers provided in the JSON stats. Never invent or recalculate figures.
            - {currencyNote}
            - Cover: (1) spending split vs {targetSplit} pace, (2) top spending driver, (3) habit momentum, and (4) one concrete action for next week.
            - No greeting, no closing fluff, no code fences.
            """;

        var requestBody = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = statsJson } } } },
            generationConfig = new { temperature = 0.2 }
        };

        try
        {
            var rawBody = await SendWithFallbackAsync(JsonSerializer.Serialize(requestBody), ct);
            return ExtractModelText(rawBody);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini weekly summary failed; falling back to deterministic summary.");
            return $"- **Total Logged:** {FormatMoneyPlain(totalSpent, currency)} (Needs {FormatMoneyPlain(needsSpent, currency)}, Wants {FormatMoneyPlain(wantsSpent, currency)}, Invest {FormatMoneyPlain(investSpent, currency)})\n" +
                   $"- **Habit Completion:** {habitCompletionPct:0.#}% across {habits.Count} active habit(s).";
        }
    }

    private static string BuildTelegramDigestHtml(
        DateOnly weekStart,
        DateOnly weekEnd,
        decimal totalSpent,
        decimal needsSpent,
        decimal wantsSpent,
        decimal investSpent,
        decimal habitCompletionPct,
        IReadOnlyList<CategorySpendRow> topCategories,
        IReadOnlyList<HabitWeeklyRow> habits,
        string summaryMarkdown,
        string currency,
        string? webBaseUrl)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🗓️ <b>Weekly Digest ({weekStart:dd MMM} – {weekEnd:dd MMM yyyy})</b>");
        sb.AppendLine();
        sb.AppendLine($"💸 <b>Total Spent:</b> {FormatMoneyHtml(totalSpent, currency)}");
        sb.AppendLine($"• Needs: {FormatMoneyHtml(needsSpent, currency)} · Wants: {FormatMoneyHtml(wantsSpent, currency)} · Invest: {FormatMoneyHtml(investSpent, currency)}");
        sb.AppendLine($"🔥 <b>Habit Consistency:</b> {habitCompletionPct:0.#}%");

        if (topCategories.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("🏷️ <b>Top Categories</b>");
            foreach (var c in topCategories.Take(5))
            {
                sb.AppendLine($"• {Encode(c.Category)} <code>[{Encode(c.Bucket)}]</code>: {FormatMoneyHtml(c.Total, currency)}");
            }
        }

        if (habits.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("✅ <b>Habits This Week</b>");
            foreach (var h in habits.Take(8))
            {
                sb.AppendLine($"• {Encode(h.HabitName)}: <b>{h.TotalValue:0.##} {Encode(h.Unit)}</b> ({h.DaysLogged}/7 days)");
            }
        }

        sb.AppendLine();
        sb.AppendLine("✨ <b>AI Highlights</b>");
        foreach (var line in summaryMarkdown.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = line.TrimStart('-', '*', '•', ' ');
            sb.AppendLine($"• {FormatBoldToHtml(cleaned)}");
        }

        if (!string.IsNullOrWhiteSpace(webBaseUrl) &&
            webBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine();
            sb.AppendLine($"📊 <a href=\"{Encode(webBaseUrl)}\">Open LedgerMate Dashboard</a>");
        }

        return sb.ToString();
    }

    private async Task<string> SendWithFallbackAsync(string jsonPayload, CancellationToken ct)
    {
        Exception? lastError = null;

        foreach (var model in _models)
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using var response = await _geminiHttp.PostAsync($"models/{model}:generateContent", content, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode)
                    return body;

                lastError = new HttpRequestException($"Gemini weekly report failed on {model} ({(int)response.StatusCode}): {body}");

                if (TransientCodes.Contains(response.StatusCode))
                {
                    if (attempt == 1)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(1200), ct);
                        continue;
                    }
                    break;
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                    break;

                throw lastError;
            }
        }

        throw lastError ?? new InvalidOperationException("All Gemini models failed.");
    }

    private static string ExtractModelText(string rawResponseBody)
    {
        using var doc = JsonDocument.Parse(rawResponseBody);
        var text = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();

        return string.IsNullOrWhiteSpace(text)
            ? throw new InvalidOperationException("Gemini response contained empty candidate text.")
            : text.Trim();
    }

    private static string FormatMoneyPlain(decimal amount, string? currency)
    {
        var code = string.IsNullOrWhiteSpace(currency) ? "INR" : currency.Trim().ToUpperInvariant();
        return code == "INR" ? $"₹{amount:N0}" : $"{code} {amount:N0}";
    }

    private static string FormatMoneyHtml(decimal amount, string? currency) =>
        Encode(FormatMoneyPlain(amount, currency));

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string FormatBoldToHtml(string text) =>
        MarkdownBoldRegex.Replace(Encode(text), "<b>$1</b>");

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }
}