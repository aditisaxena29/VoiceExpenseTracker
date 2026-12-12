using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface IWeeklyReportService
{
    Task<WeeklyReportSummary> GenerateAndSendAsync(
        long? telegramChatId = null,
        bool sendNotifications = true,
        CancellationToken ct = default);

    Task RunScheduledWeeklyDigestsAsync();

    Task<IReadOnlyList<WeeklyReportRecord>> GetRecentReportsAsync(
        int limit = 10,
        long? telegramChatId = null,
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
    private readonly IEmailService _email;
    private readonly ITelegramBotClient _telegram;
    private readonly IConfiguration _config;
    private readonly ILogger<WeeklyReportService> _logger;
    private readonly string[] _models;

    public WeeklyReportService(
        HttpClient geminiHttp,
        IDbConnectionFactory db,
        IEmailService email,
        ITelegramBotClient telegram,
        IConfiguration config,
        ILogger<WeeklyReportService> logger)
    {
        _geminiHttp = geminiHttp;
        _db = db;
        _email = email;
        _telegram = telegram;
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
        var report = await GenerateAndSendAsync(telegramChatId: null, sendNotifications: true, CancellationToken.None);
        _logger.LogInformation(
            "Hangfire weekly digest completed: ReportId={ReportId}, TotalSpent={Total}, DeliveredVia={DeliveredVia}",
            report.ReportId, report.TotalSpent, report.DeliveredVia ?? "none");
    }

    public async Task<WeeklyReportSummary> GenerateAndSendAsync(
        long? telegramChatId = null,
        bool sendNotifications = true,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn, telegramChatId);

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

        // 6. Save idempotently to public.weekly_reports
        var reportId = await UpsertWeeklyReportAsync(
            conn, user.Id, weekStart, weekEnd, totalSpent, needsSpent, wantsSpent,
            investSpent, habitCompletionPct, summaryMarkdown, ct);

        // 7. Deliver via Resend (Email) and Telegram
        var emailSent = false;
        string? emailError = null;
        var telegramSent = false;
        string? deliveredVia = null;

        if (sendNotifications)
        {
            var recipient = _config["Resend:ToEmail"];
            if (string.IsNullOrWhiteSpace(recipient))
                recipient = user.Email;

            var subject = $"Weekly Money & Habit Digest ({weekStart:dd MMM} – {weekEnd:dd MMM yyyy})";
            var htmlEmail = BuildEmailHtml(
                weekStart, weekEnd, totalSpent, needsSpent, wantsSpent, investSpent,
                habitCompletionPct, topCategories, habits, summaryMarkdown);

            (emailSent, emailError) = await _email.SendHtmlAsync(recipient, subject, htmlEmail, ct);

            if (user.TelegramChatId is not null)
            {
                try
                {
                    var telegramMsg = BuildTelegramDigestHtml(
                        weekStart, weekEnd, totalSpent, needsSpent, wantsSpent, investSpent,
                        habitCompletionPct, summaryMarkdown, emailSent);
                    await _telegram.SendMessageAsync(user.TelegramChatId.Value, telegramMsg, replyToMessageId: null, ct);
                    telegramSent = true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Weekly report saved, but Telegram notification failed.");
                }
            }

            if (emailSent || telegramSent)
            {
                deliveredVia = (emailSent, telegramSent) switch
                {
                    (true, true) => "both",
                    (true, false) => "email",
                    _ => "telegram"
                };

                try
                {
                    await conn.ExecuteAsync(
                        """
                        UPDATE public.weekly_reports
                        SET delivered_via = @DeliveredVia,
                            sent_at = NOW()
                        WHERE id = @Id;
                        """,
                        new { Id = reportId, DeliveredVia = deliveredVia });
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not update delivered_via/sent_at on public.weekly_reports.");
                }
            }
        }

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
            EmailSent: emailSent,
            TelegramSent: telegramSent,
            DeliveredVia: deliveredVia,
            EmailError: emailError,
            TopCategories: topCategories,
            Habits: habits);
    }

    public async Task<IReadOnlyList<WeeklyReportRecord>> GetRecentReportsAsync(
        int limit = 10,
        long? telegramChatId = null,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn, telegramChatId);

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
            new { UserId = user.Id, Limit = Math.Clamp(limit, 1, 52) });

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

    private async Task<Guid> UpsertWeeklyReportAsync(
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
        await using var tx = await conn.BeginTransactionAsync(ct);

        var weekStartDate = weekStart.ToDateTime(TimeOnly.MinValue);
        var weekEndDate = weekEnd.ToDateTime(TimeOnly.MinValue);

        var existingId = await conn.QuerySingleOrDefaultAsync<Guid?>(
            """
            SELECT id FROM public.weekly_reports
            WHERE user_id = @UserId AND week_start = @WeekStart AND week_end = @WeekEnd
            LIMIT 1;
            """,
            new { UserId = userId, WeekStart = weekStartDate, WeekEnd = weekEndDate },
            transaction: tx);

        Guid reportId;
        if (existingId is not null)
        {
            reportId = existingId.Value;
            await conn.ExecuteAsync(
                """
                UPDATE public.weekly_reports
                SET total_spent = @TotalSpent,
                    needs_spent = @NeedsSpent,
                    wants_spent = @WantsSpent,
                    invest_spent = @InvestSpent,
                    habit_completion_pct = @HabitCompletionPct,
                    summary_markdown = @SummaryMarkdown
                WHERE id = @Id;
                """,
                new
                {
                    Id = reportId,
                    TotalSpent = totalSpent,
                    NeedsSpent = needsSpent,
                    WantsSpent = wantsSpent,
                    InvestSpent = investSpent,
                    HabitCompletionPct = habitCompletionPct,
                    SummaryMarkdown = summaryMarkdown
                },
                transaction: tx);
        }
        else
        {
            reportId = await conn.ExecuteScalarAsync<Guid>(
                """
                INSERT INTO public.weekly_reports
                    (user_id, week_start, week_end, total_spent, needs_spent, wants_spent, invest_spent, habit_completion_pct, summary_markdown)
                VALUES
                    (@UserId, @WeekStart, @WeekEnd, @TotalSpent, @NeedsSpent, @WantsSpent, @InvestSpent, @HabitCompletionPct, @SummaryMarkdown)
                RETURNING id;
                """,
                new
                {
                    UserId = userId,
                    WeekStart = weekStartDate,
                    WeekEnd = weekEndDate,
                    TotalSpent = totalSpent,
                    NeedsSpent = needsSpent,
                    WantsSpent = wantsSpent,
                    InvestSpent = investSpent,
                    HabitCompletionPct = habitCompletionPct,
                    SummaryMarkdown = summaryMarkdown
                },
                transaction: tx);
        }

        await tx.CommitAsync(ct);
        return reportId;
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
        var statsJson = JsonSerializer.Serialize(new
        {
            window = $"{weekStart:yyyy-MM-dd} to {weekEnd:yyyy-MM-dd}",
            currency,
            monthlyIncome = profile?.MonthlyIncome,
            targetSplit = profile is null ? "50/30/20" : $"{profile.NeedsPct}/{profile.WantsPct}/{profile.InvestPct}",
            totalSpent,
            needsSpent,
            wantsSpent,
            investSpent,
            habitCompletionPct,
            topCategories,
            habits
        });

        var systemPrompt = """
            You write a crisp, practical weekly personal finance and habit coaching summary.
            Rules:
            - Output 4 to 5 concise bullet points in plain Markdown (using '- ' bullets and **bold** for key figures).
            - Use ONLY the exact numbers provided in the JSON stats. Never invent or recalculate figures.
            - Format INR amounts with ₹.
            - Cover: (1) spending split vs 50/30/20 pace, (2) top spending driver, (3) habit momentum, and (4) one concrete action for next week.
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
            return $"- **Total Logged:** ₹{totalSpent:N0} (Needs ₹{needsSpent:N0}, Wants ₹{wantsSpent:N0}, Invest ₹{investSpent:N0})\n" +
                   $"- **Habit Completion:** {habitCompletionPct:0.#}% across {habits.Count} active habit(s).";
        }
    }

    private static string BuildEmailHtml(
        DateOnly weekStart,
        DateOnly weekEnd,
        decimal totalSpent,
        decimal needsSpent,
        decimal wantsSpent,
        decimal investSpent,
        decimal habitCompletionPct,
        IReadOnlyList<CategorySpendRow> topCategories,
        IReadOnlyList<HabitWeeklyRow> habits,
        string summaryMarkdown)
    {
        var categoryRows = new StringBuilder();
        foreach (var c in topCategories)
        {
            categoryRows.Append(
                $"<tr><td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;'>{Encode(c.Category)}</td>" +
                $"<td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;text-transform:capitalize;'>{Encode(c.Bucket)}</td>" +
                $"<td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;text-align:right;font-weight:600;'>₹{c.Total:N0}</td></tr>");
        }

        var habitRows = new StringBuilder();
        foreach (var h in habits)
        {
            habitRows.Append(
                $"<tr><td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;'>{Encode(h.HabitName)}</td>" +
                $"<td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;text-align:right;'>{h.TotalValue:0.##} {Encode(h.Unit)}</td>" +
                $"<td style='padding:8px 12px;border-bottom:1px solid #e5e7eb;text-align:right;'>{h.DaysLogged} / 7 days</td></tr>");
        }

        var summaryItems = new StringBuilder();
        foreach (var line in summaryMarkdown.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = line.TrimStart('-', '*', '•', ' ');
            summaryItems.Append($"<li style='margin-bottom:8px;line-height:1.5;'>{FormatBoldToHtml(cleaned)}</li>");
        }

        return $$"""
            <!DOCTYPE html>
            <html>
            <body style="font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;background:#f9fafb;color:#111827;padding:24px;">
              <div style="max-width:620px;margin:0 auto;background:#ffffff;border:1px solid #e5e7eb;border-radius:12px;overflow:hidden;">
                <div style="background:#111827;color:#ffffff;padding:20px 24px;">
                  <h2 style="margin:0;font-size:20px;">Weekly Money &amp; Habit Digest</h2>
                  <p style="margin:6px 0 0;color:#d1d5db;font-size:13px;">{{weekStart:dd MMM yyyy}} – {{weekEnd:dd MMM yyyy}}</p>
                </div>

                <div style="padding:24px;">
                  <table style="width:100%;border-collapse:collapse;margin-bottom:20px;">
                    <tr>
                      <td style="padding:12px;background:#f3f4f6;border-radius:8px;text-align:center;">
                        <div style="font-size:12px;color:#6b7280;">Total</div>
                        <div style="font-size:18px;font-weight:700;">₹{{totalSpent:N0}}</div>
                      </td>
                      <td style="width:8px;"></td>
                      <td style="padding:12px;background:#ecfdf5;border-radius:8px;text-align:center;">
                        <div style="font-size:12px;color:#047857;">Needs</div>
                        <div style="font-size:18px;font-weight:700;color:#065f46;">₹{{needsSpent:N0}}</div>
                      </td>
                      <td style="width:8px;"></td>
                      <td style="padding:12px;background:#fef3c7;border-radius:8px;text-align:center;">
                        <div style="font-size:12px;color:#b45309;">Wants</div>
                        <div style="font-size:18px;font-weight:700;color:#92400e;">₹{{wantsSpent:N0}}</div>
                      </td>
                      <td style="width:8px;"></td>
                      <td style="padding:12px;background:#eff6ff;border-radius:8px;text-align:center;">
                        <div style="font-size:12px;color:#1d4ed8;">Invest</div>
                        <div style="font-size:18px;font-weight:700;color:#1e40af;">₹{{investSpent:N0}}</div>
                      </td>
                    </tr>
                  </table>

                  <h3 style="margin:0 0 10px;font-size:15px;">AI Weekly Highlights</h3>
                  <ul style="padding-left:20px;margin:0 0 22px;color:#374151;font-size:14px;">
                    {{summaryItems}}
                  </ul>

                  <h3 style="margin:0 0 8px;font-size:15px;">Top Spending Categories</h3>
                  <table style="width:100%;border-collapse:collapse;font-size:14px;margin-bottom:22px;">
                    <thead>
                      <tr style="background:#f9fafb;text-align:left;color:#6b7280;">
                        <th style="padding:8px 12px;">Category</th>
                        <th style="padding:8px 12px;">Bucket</th>
                        <th style="padding:8px 12px;text-align:right;">Amount</th>
                      </tr>
                    </thead>
                    <tbody>
                      {{(categoryRows.Length > 0 ? categoryRows.ToString() : "<tr><td colspan='3' style='padding:10px 12px;color:#6b7280;'>No expenses logged this week.</td></tr>")}}
                    </tbody>
                  </table>

                  <h3 style="margin:0 0 8px;font-size:15px;">Habits ({{habitCompletionPct:0.#}}% Completion)</h3>
                  <table style="width:100%;border-collapse:collapse;font-size:14px;">
                    <thead>
                      <tr style="background:#f9fafb;text-align:left;color:#6b7280;">
                        <th style="padding:8px 12px;">Habit</th>
                        <th style="padding:8px 12px;text-align:right;">Total</th>
                        <th style="padding:8px 12px;text-align:right;">Consistency</th>
                      </tr>
                    </thead>
                    <tbody>
                      {{(habitRows.Length > 0 ? habitRows.ToString() : "<tr><td colspan='3' style='padding:10px 12px;color:#6b7280;'>No active habits tracked yet.</td></tr>")}}
                    </tbody>
                  </table>
                </div>
              </div>
            </body>
            </html>
            """;
    }

    private static string BuildTelegramDigestHtml(
        DateOnly weekStart,
        DateOnly weekEnd,
        decimal totalSpent,
        decimal needsSpent,
        decimal wantsSpent,
        decimal investSpent,
        decimal habitCompletionPct,
        string summaryMarkdown,
        bool emailSent)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"🗓️ <b>Weekly Digest ({weekStart:dd MMM} – {weekEnd:dd MMM})</b>");
        sb.AppendLine($"💸 <b>Total:</b> ₹{totalSpent:N0} · Needs ₹{needsSpent:N0} · Wants ₹{wantsSpent:N0} · Invest ₹{investSpent:N0}");
        sb.AppendLine($"🔥 <b>Habit Consistency:</b> {habitCompletionPct:0.#}%");
        sb.AppendLine();
        sb.AppendLine(FormatBoldToHtml(summaryMarkdown));
        if (emailSent)
        {
            sb.AppendLine();
            sb.AppendLine("📧 <i>Full HTML report also sent to your email.</i>");
        }
        return sb.ToString();
    }

    private async Task<UserRecord> ResolveUserAsync(NpgsqlConnection conn, long? telegramChatId)
    {
        var chatId = telegramChatId;
        if (chatId is null && long.TryParse(_config["Telegram:AllowedChatId"], out var configuredChatId))
            chatId = configuredChatId;

        var user = chatId is not null
            ? await conn.QuerySingleOrDefaultAsync<UserRecord>(
                "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
                new { ChatId = chatId })
            : null;

        user ??= await conn.QueryFirstOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users ORDER BY created_at ASC LIMIT 1;");

        return user ?? throw new InvalidOperationException("No user found in public.users.");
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

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string FormatBoldToHtml(string text) =>
        MarkdownBoldRegex.Replace(Encode(text), "<b>$1</b>");

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }
}