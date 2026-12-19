using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Telemetry;

namespace VoiceTracker.Api.Services;

public interface IDashboardService
{
    Task<DashboardOverviewResponse> GetOverviewAsync(string? month = null, CancellationToken ct = default);
    Task<PagedExpensesResponse> GetExpensesAsync(
        string? bucket,
        string? category,
        string? search,
        DateOnly? from,
        DateOnly? to,
        int limit = 50,
        int offset = 0,
        CancellationToken ct = default);
    Task<bool> DeleteExpenseAsync(Guid expenseId, CancellationToken ct = default);
    Task<IReadOnlyList<HabitStatusDto>> GetHabitsAsync(int days = 7, CancellationToken ct = default);
    Task<ExpenseItemDto?> UpdateExpenseAsync(Guid expenseId, UpdateExpenseRequest request, CancellationToken ct = default);
    Task<HabitDefinitionRow> CreateHabitAsync(CreateHabitRequest request, CancellationToken ct = default);
    Task<HabitDefinitionRow?> UpdateHabitAsync(Guid habitId, UpdateHabitRequest request, CancellationToken ct = default);
    Task<HabitLogPoint?> LogHabitAsync(Guid habitId, LogHabitRequest request, CancellationToken ct = default);
    Task<bool> DeleteHabitLogAsync(Guid logId, CancellationToken ct = default);
    Task<BudgetProfileSummary> GetBudgetProfileAsync(CancellationToken ct = default);
    Task<BudgetProfileSummary> UpdateBudgetProfileAsync(UpdateBudgetProfileRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<JsonElement>> GetWeeklyReportsAsync(int limit = 20, CancellationToken ct = default);
}

public sealed class DashboardService : IDashboardService
{
    private readonly IDbConnectionFactory _db;
    private readonly IFinancialRulesEngine _rules;
    private readonly IConfiguration _config;

    public DashboardService(
        IDbConnectionFactory db,
        IFinancialRulesEngine rules,
        IConfiguration config)
    {
        _db = db;
        _rules = rules;
        _config = config;
    }

    public async Task<DashboardOverviewResponse> GetOverviewAsync(string? month = null, CancellationToken ct = default)
    {
        using var activity = AppTelemetry.ActivitySource.StartActivity("dashboard.overview");
        AppTelemetry.DashboardQueriesCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "overview"));

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var tz = ResolveTimeZone(user.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);

        DateTime monthStartLocal;
        if (!string.IsNullOrWhiteSpace(month) &&
            DateTime.TryParseExact(month.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            monthStartLocal = new DateTime(parsed.Year, parsed.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        }
        else
        {
            monthStartLocal = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        }

        var monthEndLocal = monthStartLocal.AddMonths(1);
        var monthStartUtc = new DateTimeOffset(monthStartLocal, tz.GetUtcOffset(monthStartLocal)).ToUniversalTime();
        var monthEndUtc = new DateTimeOffset(monthEndLocal, tz.GetUtcOffset(monthEndLocal)).ToUniversalTime();

        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        var bucketTotals = (await conn.QueryAsync<(string Bucket, decimal Total, int TxCount)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total, COUNT(*)::int AS tx_count
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, StartUtc = monthStartUtc, EndUtc = monthEndUtc })).ToList();

        var spentByBucket = bucketTotals.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        var snapshots = _rules.ComputeMonthlyBudget(profile, spentByBucket);
        var totalSpent = bucketTotals.Sum(x => x.Total);
        var txCount = bucketTotals.Sum(x => x.TxCount);

        var categories = (await conn.QueryAsync<CategorySpendRow>(
            """
            SELECT category, bucket, COALESCE(SUM(amount), 0) AS total, COUNT(*)::int AS tx_count
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY category, bucket
            ORDER BY total DESC;
            """,
            new { UserId = user.Id, StartUtc = monthStartUtc, EndUtc = monthEndUtc })).ToList();

        var dailyTrend = (await conn.QueryAsync<DailySpendPoint>(
            """
            SELECT
                (occurred_at AT TIME ZONE @Tz)::date::timestamp AS date,
                COALESCE(SUM(amount), 0) AS total,
                COALESCE(SUM(CASE WHEN bucket = 'needs' THEN amount ELSE 0 END), 0) AS needs,
                COALESCE(SUM(CASE WHEN bucket = 'wants' THEN amount ELSE 0 END), 0) AS wants,
                COALESCE(SUM(CASE WHEN bucket = 'invest' THEN amount ELSE 0 END), 0) AS invest
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY (occurred_at AT TIME ZONE @Tz)::date
            ORDER BY date ASC;
            """,
            new { UserId = user.Id, StartUtc = monthStartUtc, EndUtc = monthEndUtc, Tz = user.Timezone })).ToList();

        var recentExpenses = (await conn.QueryAsync<ExpenseItemDto>(
            """
            SELECT id, amount, category, bucket, merchant, description, occurred_at, created_at
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            ORDER BY occurred_at DESC, created_at DESC
            LIMIT 8;
            """,
            new { UserId = user.Id, StartUtc = monthStartUtc, EndUtc = monthEndUtc })).ToList();

        var habits = await LoadHabitStatusesAsync(conn, user, days: 7);

        var profileSummary = profile is not null
            ? new BudgetProfileSummary(profile.MonthlyIncome, profile.NeedsPct, profile.WantsPct, profile.InvestPct)
            : new BudgetProfileSummary(0m, 50, 30, 20);

        return new DashboardOverviewResponse(
            Month: monthStartLocal.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            Currency: user.Currency,
            Timezone: user.Timezone,
            TotalSpent: totalSpent,
            TransactionCount: txCount,
            BudgetProfile: profileSummary,
            Buckets: snapshots,
            Categories: categories,
            DailyTrend: dailyTrend,
            RecentExpenses: recentExpenses,
            Habits: habits);
    }

    public async Task<PagedExpensesResponse> GetExpensesAsync(
        string? bucket,
        string? category,
        string? search,
        DateOnly? from,
        DateOnly? to,
        int limit = 50,
        int offset = 0,
        CancellationToken ct = default)
    {
        using var activity = AppTelemetry.ActivitySource.StartActivity("dashboard.expenses");
        AppTelemetry.DashboardQueriesCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "expenses"));

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);
        var tz = ResolveTimeZone(user.Timezone);

        var safeLimit = Math.Clamp(limit, 1, 200);
        var safeOffset = Math.Max(0, offset);

        DateTimeOffset? fromUtc = null;
        if (from is not null)
        {
            var localStart = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            fromUtc = new DateTimeOffset(localStart, tz.GetUtcOffset(localStart)).ToUniversalTime();
        }

        DateTimeOffset? toExclusiveUtc = null;
        if (to is not null)
        {
            var localEnd = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            toExclusiveUtc = new DateTimeOffset(localEnd, tz.GetUtcOffset(localEnd)).ToUniversalTime();
        }

        var args = new
        {
            UserId = user.Id,
            Bucket = string.IsNullOrWhiteSpace(bucket) ? null : bucket.Trim().ToLowerInvariant(),
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            Search = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%",
            FromUtc = fromUtc,
            ToExclusiveUtc = toExclusiveUtc,
            Limit = safeLimit,
            Offset = safeOffset
        };

        const string whereClause = """
            WHERE user_id = @UserId
              AND (@Bucket::text IS NULL OR LOWER(bucket) = @Bucket)
              AND (@Category::text IS NULL OR LOWER(category) = LOWER(@Category))
              AND (@Search::text IS NULL OR merchant ILIKE @Search OR description ILIKE @Search OR category ILIKE @Search)
              AND (@FromUtc::timestamptz IS NULL OR occurred_at >= @FromUtc)
              AND (@ToExclusiveUtc::timestamptz IS NULL OR occurred_at < @ToExclusiveUtc)
            """;

        var summary = await conn.QuerySingleAsync<(int TotalCount, decimal FilteredTotal)>(
            $"""
            SELECT COUNT(*)::int AS total_count, COALESCE(SUM(amount), 0) AS filtered_total
            FROM public.expenses
            {whereClause};
            """,
            args);

        var items = (await conn.QueryAsync<ExpenseItemDto>(
            $"""
            SELECT id, amount, category, bucket, merchant, description, occurred_at, created_at
            FROM public.expenses
            {whereClause}
            ORDER BY occurred_at DESC, created_at DESC
            LIMIT @Limit OFFSET @Offset;
            """,
            args)).ToList();

        return new PagedExpensesResponse(
            TotalCount: summary.TotalCount,
            Limit: safeLimit,
            Offset: safeOffset,
            FilteredTotal: summary.FilteredTotal,
            Items: items);
    }

    public async Task<bool> DeleteExpenseAsync(Guid expenseId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var deleted = await conn.ExecuteAsync(
            "DELETE FROM public.expenses WHERE id = @Id AND user_id = @UserId;",
            new { Id = expenseId, UserId = user.Id });

        return deleted > 0;
    }

    public async Task<ExpenseItemDto?> UpdateExpenseAsync(
        Guid expenseId,
        UpdateExpenseRequest request,
        CancellationToken ct = default)
    {
        if (request.Amount <= 0m)
            throw new ArgumentException("Amount must be greater than zero.");

        var category = request.Category?.Trim();
        if (string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Category is required.");

        var bucket = request.Bucket?.Trim().ToLowerInvariant();
        if (bucket is not ("needs" or "wants" or "invest"))
            throw new ArgumentException("Bucket must be one of: needs, wants, invest.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        return await conn.QuerySingleOrDefaultAsync<ExpenseItemDto>(
            """
            UPDATE public.expenses
            SET amount = @Amount,
                category = @Category,
                bucket = @Bucket,
                merchant = @Merchant,
                description = @Description,
                occurred_at = @OccurredAt
            WHERE id = @Id AND user_id = @UserId
            RETURNING id, amount, category, bucket, merchant, description, occurred_at, created_at;
            """,
            new
            {
                Id = expenseId,
                UserId = user.Id,
                Amount = Math.Round(request.Amount, 2, MidpointRounding.AwayFromZero),
                Category = category,
                Bucket = bucket,
                Merchant = string.IsNullOrWhiteSpace(request.Merchant) ? null : request.Merchant.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                OccurredAt = request.OccurredAt.ToUniversalTime()
            });
    }

    public async Task<IReadOnlyList<HabitStatusDto>> GetHabitsAsync(int days = 7, CancellationToken ct = default)
    {
        using var activity = AppTelemetry.ActivitySource.StartActivity("dashboard.habits");
        AppTelemetry.DashboardQueriesCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "habits"));

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);
        return await LoadHabitStatusesAsync(conn, user, Math.Clamp(days, 1, 90));
    }

    public async Task<HabitDefinitionRow> CreateHabitAsync(
        CreateHabitRequest request,
        CancellationToken ct = default)
    {
        var name = request.Name?.Trim();
        var unit = request.Unit?.Trim();
        var cadence = request.Cadence?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Habit name is required.");
        if (string.IsNullOrWhiteSpace(unit))
            throw new ArgumentException("Unit is required (e.g. km, pages, mins).");
        if (request.TargetValue <= 0m)
            throw new ArgumentException("Target value must be greater than zero.");
        if (cadence is not ("daily" or "weekly"))
            throw new ArgumentException("Cadence must be 'daily' or 'weekly'.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        try
        {
            return await conn.QuerySingleAsync<HabitDefinitionRow>(
                """
                INSERT INTO public.habits (user_id, name, unit, target_value, cadence, is_active)
                VALUES (@UserId, @Name, @Unit, @TargetValue, @Cadence, TRUE)
                RETURNING id, name, unit, target_value, cadence, is_active;
                """,
                new
                {
                    UserId = user.Id,
                    Name = name,
                    Unit = unit,
                    TargetValue = Math.Round(request.TargetValue, 2, MidpointRounding.AwayFromZero),
                    Cadence = cadence
                });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ArgumentException($"A habit named '{name}' already exists.");
        }
    }

    public async Task<HabitDefinitionRow?> UpdateHabitAsync(
        Guid habitId,
        UpdateHabitRequest request,
        CancellationToken ct = default)
    {
        var name = request.Name?.Trim();
        var unit = request.Unit?.Trim();
        var cadence = request.Cadence?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Habit name is required.");
        if (string.IsNullOrWhiteSpace(unit))
            throw new ArgumentException("Unit is required.");
        if (request.TargetValue <= 0m)
            throw new ArgumentException("Target value must be greater than zero.");
        if (cadence is not ("daily" or "weekly"))
            throw new ArgumentException("Cadence must be 'daily' or 'weekly'.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        try
        {
            return await conn.QuerySingleOrDefaultAsync<HabitDefinitionRow>(
                """
                UPDATE public.habits
                SET name = @Name,
                    unit = @Unit,
                    target_value = @TargetValue,
                    cadence = @Cadence,
                    is_active = @IsActive
                WHERE id = @Id AND user_id = @UserId
                RETURNING id, name, unit, target_value, cadence, is_active;
                """,
                new
                {
                    Id = habitId,
                    UserId = user.Id,
                    Name = name,
                    Unit = unit,
                    TargetValue = Math.Round(request.TargetValue, 2, MidpointRounding.AwayFromZero),
                    Cadence = cadence,
                    request.IsActive
                });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ArgumentException($"Another habit named '{name}' already exists.");
        }
    }

    public async Task<HabitLogPoint?> LogHabitAsync(
        Guid habitId,
        LogHabitRequest request,
        CancellationToken ct = default)
    {
        if (request.Value <= 0m)
            throw new ArgumentException("Logged value must be greater than zero.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var ownsHabit = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM public.habits WHERE id = @Id AND user_id = @UserId AND is_active = TRUE);",
            new { Id = habitId, UserId = user.Id });

        if (!ownsHabit)
            return null;

        var tz = ResolveTimeZone(user.Timezone);
        var todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz).DateTime);
        var loggedDate = request.LoggedDate ?? todayLocal;

        return await conn.QuerySingleAsync<HabitLogPoint>(
            """
            INSERT INTO public.habit_logs (user_id, habit_id, value, logged_date)
            VALUES (@UserId, @HabitId, @Value, @LoggedDate)
            RETURNING id, habit_id, value, logged_date::timestamp AS logged_date;
            """,
            new
            {
                UserId = user.Id,
                HabitId = habitId,
                Value = Math.Round(request.Value, 2, MidpointRounding.AwayFromZero),
                LoggedDate = loggedDate.ToDateTime(TimeOnly.MinValue)
            });
    }

    public async Task<bool> DeleteHabitLogAsync(Guid logId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var deleted = await conn.ExecuteAsync(
            """
            DELETE FROM public.habit_logs hl
            USING public.habits h
            WHERE hl.habit_id = h.id
              AND hl.id = @LogId
              AND h.user_id = @UserId;
            """,
            new { LogId = logId, UserId = user.Id });

        return deleted > 0;
    }

    public async Task<BudgetProfileSummary> GetBudgetProfileAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        return profile is not null
            ? new BudgetProfileSummary(profile.MonthlyIncome, profile.NeedsPct, profile.WantsPct, profile.InvestPct)
            : new BudgetProfileSummary(0m, 50, 30, 20);
    }

    public async Task<BudgetProfileSummary> UpdateBudgetProfileAsync(
        UpdateBudgetProfileRequest request,
        CancellationToken ct = default)
    {
        if (request.MonthlyIncome < 0m)
            throw new ArgumentException("Monthly income cannot be negative.");

        if (request.NeedsPct < 0 || request.WantsPct < 0 || request.InvestPct < 0)
            throw new ArgumentException("Budget percentages cannot be negative.");

        if (request.NeedsPct + request.WantsPct + request.InvestPct != 100)
            throw new ArgumentException("Needs, Wants, and Invest percentages must sum to exactly 100.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);

        var updated = await conn.QuerySingleAsync<BudgetProfileRecord>(
            """
            INSERT INTO public.budget_profiles (user_id, monthly_income, needs_pct, wants_pct, invest_pct)
            VALUES (@UserId, @MonthlyIncome, @NeedsPct, @WantsPct, @InvestPct)
            ON CONFLICT (user_id) DO UPDATE
            SET monthly_income = EXCLUDED.monthly_income,
                needs_pct = EXCLUDED.needs_pct,
                wants_pct = EXCLUDED.wants_pct,
                invest_pct = EXCLUDED.invest_pct
            RETURNING *;
            """,
            new
            {
                UserId = user.Id,
                MonthlyIncome = Math.Round(request.MonthlyIncome, 2, MidpointRounding.AwayFromZero),
                request.NeedsPct,
                request.WantsPct,
                request.InvestPct
            });

        return new BudgetProfileSummary(
            updated.MonthlyIncome,
            updated.NeedsPct,
            updated.WantsPct,
            updated.InvestPct);
    }

    public async Task<IReadOnlyList<JsonElement>> GetWeeklyReportsAsync(int limit = 20, CancellationToken ct = default)
    {
        using var activity = AppTelemetry.ActivitySource.StartActivity("dashboard.weekly_reports");
        AppTelemetry.DashboardQueriesCounter.Add(1, new KeyValuePair<string, object?>("endpoint", "weekly_reports"));

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await ResolveUserAsync(conn);
        var safeLimit = Math.Clamp(limit, 1, 52);

        var rawRows = await conn.QueryAsync<string>(
            """
            SELECT to_jsonb(r)::text
            FROM public.weekly_reports r
            WHERE r.user_id = @UserId
            ORDER BY COALESCE(
                to_jsonb(r)->>'week_start',
                to_jsonb(r)->>'period_start',
                to_jsonb(r)->>'created_at',
                to_jsonb(r)->>'sent_at',
                ''
            ) DESC
            LIMIT @Limit;
            """,
            new { UserId = user.Id, Limit = safeLimit });

        var list = new List<JsonElement>();
        foreach (var json in rawRows)
        {
            using var doc = JsonDocument.Parse(json);
            list.Add(doc.RootElement.Clone());
        }

        return list;
    }

    private static async Task<IReadOnlyList<HabitStatusDto>> LoadHabitStatusesAsync(
        NpgsqlConnection conn,
        UserRecord user,
        int days)
    {
        var tz = ResolveTimeZone(user.Timezone);
        var todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz).DateTime);
        var windowStart = todayLocal.AddDays(-(days - 1));
        var streakLookback = todayLocal.AddDays(-60);

        var habits = (await conn.QueryAsync<HabitDefinitionRow>(
            """
            SELECT id, name, unit, target_value, cadence, is_active
            FROM public.habits
            WHERE user_id = @UserId AND is_active = TRUE
            ORDER BY name ASC;
            """,
            new { UserId = user.Id })).ToList();

        if (habits.Count == 0)
            return [];

        var logs = (await conn.QueryAsync<HabitLogPoint>(
            """
            SELECT hl.id, hl.habit_id, hl.value, hl.logged_date::timestamp AS logged_date
            FROM public.habit_logs hl
            INNER JOIN public.habits h ON h.id = hl.habit_id
            WHERE h.user_id = @UserId
              AND h.is_active = TRUE
              AND hl.logged_date >= @Lookback
            ORDER BY hl.logged_date DESC;
            """,
            new
            {
                UserId = user.Id,
                Lookback = streakLookback.ToDateTime(TimeOnly.MinValue)
            })).ToList();

        var logsByHabit = logs.GroupBy(l => l.HabitId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<HabitStatusDto>(habits.Count);

        foreach (var h in habits)
        {
            var habitLogs = logsByHabit.GetValueOrDefault(h.Id, []);
            var windowLogs = habitLogs
                .Where(l => DateOnly.FromDateTime(l.LoggedDate) >= windowStart && DateOnly.FromDateTime(l.LoggedDate) <= todayLocal)
                .ToList();

            var windowTotal = windowLogs.Sum(l => l.Value);
            var daysLogged = windowLogs.Select(l => DateOnly.FromDateTime(l.LoggedDate)).Distinct().Count();
            var streak = ComputeCurrentStreak(habitLogs, todayLocal);

            decimal completionPct;
            if (h.TargetValue > 0m)
            {
                var windowTarget = string.Equals(h.Cadence, "weekly", StringComparison.OrdinalIgnoreCase)
                    ? h.TargetValue * (days / 7m)
                    : h.TargetValue * days;
                completionPct = windowTarget > 0m
                    ? Math.Round(Math.Min(1m, windowTotal / windowTarget) * 100m, 1, MidpointRounding.AwayFromZero)
                    : 0m;
            }
            else
            {
                completionPct = Math.Round(Math.Min(1m, (decimal)daysLogged / days) * 100m, 1, MidpointRounding.AwayFromZero);
            }

            result.Add(new HabitStatusDto(
                Id: h.Id,
                Name: h.Name,
                Unit: h.Unit,
                TargetValue: h.TargetValue,
                Cadence: h.Cadence,
                WindowTotal: windowTotal,
                DaysLogged: daysLogged,
                CurrentStreakDays: streak,
                CompletionPct: completionPct,
                RecentLogs: windowLogs));
        }

        return result;
    }

    private static int ComputeCurrentStreak(IReadOnlyList<HabitLogPoint> logs, DateOnly today)
    {
        var loggedDays = logs.Select(l => DateOnly.FromDateTime(l.LoggedDate)).ToHashSet();
        if (loggedDays.Count == 0)
            return 0;

        // Keep streak alive if user logged yesterday and hasn't logged today yet
        var cursor = loggedDays.Contains(today)
            ? today
            : loggedDays.Contains(today.AddDays(-1)) ? today.AddDays(-1) : DateOnly.MinValue;

        if (cursor == DateOnly.MinValue)
            return 0;

        var streak = 0;
        while (loggedDays.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    private async Task<UserRecord> ResolveUserAsync(NpgsqlConnection conn)
    {
        UserRecord? user = null;
        if (long.TryParse(_config["Telegram:AllowedChatId"], out var chatId))
        {
            user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
                "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
                new { ChatId = chatId });
        }

        user ??= await conn.QueryFirstOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users ORDER BY created_at ASC LIMIT 1;");

        return user ?? throw new InvalidOperationException("No user found in public.users.");
    }

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }
}