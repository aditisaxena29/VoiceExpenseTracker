using System.Globalization;
using Dapper;
using Npgsql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface IVoiceIngestionService
{
    Task<IngestionResult> IngestForUserAsync(
        Guid userId,
        string transcript,
        string channel,
        string messageType,
        string externalMessageId,
        CancellationToken ct = default);

    Task<IngestionResult> IngestTranscriptAsync(
        string transcript,
        string channel,
        string messageType,
        string externalMessageId,
        long? telegramChatId = null,
        CancellationToken ct = default);
}

public sealed class VoiceIngestionService : IVoiceIngestionService
{
    private readonly IDbConnectionFactory _db;
    private readonly IExtractionService _extractor;
    private readonly IFinancialRulesEngine _rules;
    private readonly ILogger<VoiceIngestionService> _logger;

    public VoiceIngestionService(
        IDbConnectionFactory db,
        IExtractionService extractor,
        IFinancialRulesEngine rules,
        ILogger<VoiceIngestionService> logger)
    {
        _db = db;
        _extractor = extractor;
        _rules = rules;
        _logger = logger;
    }

    public async Task<IngestionResult> IngestForUserAsync(
        Guid userId,
        string transcript,
        string channel,
        string messageType,
        string externalMessageId,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE id = @UserId;",
            new { UserId = userId })
            ?? throw new UnauthorizedAccessException("User profile not found for authenticated account.");

        return await IngestCoreAsync(conn, user, transcript, channel, messageType, externalMessageId, ct);
    }

    public async Task<IngestionResult> IngestTranscriptAsync(
        string transcript,
        string channel,
        string messageType,
        string externalMessageId,
        long? telegramChatId = null,
        CancellationToken ct = default)
    {
        if (telegramChatId is null)
            throw new InvalidOperationException("telegramChatId is required; use IngestForUserAsync for authenticated web requests.");

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
            new { ChatId = telegramChatId.Value })
            ?? throw new UnauthorizedAccessException("This Telegram account is not linked to a LedgerMate user.");

        return await IngestCoreAsync(conn, user, transcript, channel, messageType, externalMessageId, ct);
    }

    private async Task<IngestionResult> IngestCoreAsync(
        NpgsqlConnection conn,
        UserRecord user,
        string transcript,
        string channel,
        string messageType,
        string externalMessageId,
        CancellationToken ct)
    {
        // 1. Per-user idempotency gate matching uq_inbound_user_channel_ext_id
        var insertedMessageId = await conn.ExecuteScalarAsync<Guid?>(
            """
            INSERT INTO public.inbound_messages
                (user_id, channel, external_message_id, message_type, transcript, status)
            VALUES
                (@UserId, @Channel, @ExternalMessageId, @MessageType, @Transcript, 'transcribed')
            ON CONFLICT (user_id, channel, external_message_id) DO NOTHING
            RETURNING id;
            """,
            new
            {
                UserId = user.Id,
                Channel = channel,
                ExternalMessageId = externalMessageId,
                MessageType = messageType,
                Transcript = transcript
            });

        if (insertedMessageId is null)
        {
            var existingId = await conn.ExecuteScalarAsync<Guid>(
                """
                SELECT id
                FROM public.inbound_messages
                WHERE user_id = @UserId
                  AND channel = @Channel
                  AND external_message_id = @ExternalMessageId;
                """,
                new { UserId = user.Id, Channel = channel, ExternalMessageId = externalMessageId });

            var existingBudget = await LoadMonthlyBudgetSnapshotAsync(conn, user);
            return new IngestionResult(
                InboundMessageId: existingId,
                WasDuplicate: true,
                Status: "duplicate_ignored",
                Transcript: transcript,
                Confidence: 1.0,
                ClarificationNeeded: null,
                SavedExpenses: [],
                SavedHabits: [],
                MonthlyBudgetSnapshot: existingBudget);
        }

        var messageId = insertedMessageId.Value;

        try
        {
            // 2. Call Gemini Flash for structured JSON extraction
            var extraction = await _extractor.ExtractAsync(transcript, user.Timezone, ct);
            var payload = extraction.Payload;

            var userTz = ResolveTimeZone(user.Timezone);
            var hasLlmClarification = !string.IsNullOrWhiteSpace(payload.ClarificationNeeded);
            var clarificationNotes = new List<string>();
            if (hasLlmClarification)
                clarificationNotes.Add(payload.ClarificationNeeded!.Trim());

            var needsClarification = false;
            var normalizedExpenses = new List<NormalizedExpense>();

            foreach (var e in payload.Expenses)
            {
                var resolved = ResolveExpenseAmount(
                    fallbackAmount: e.Amount,
                    amountFormula: e.AmountFormula,
                    rawDescription: e.Description,
                    itemLabel: e.Description ?? e.Category,
                    hasExistingClarification: hasLlmClarification);

                if (resolved.Outcome != AmountOutcome.Log)
                {
                    if (resolved.Outcome == AmountOutcome.NeedsClarification)
                        needsClarification = true;

                    if (!string.IsNullOrWhiteSpace(resolved.Note))
                        clarificationNotes.Add(resolved.Note);

                    continue;
                }

                var expenseToNormalize = new ExtractedExpenseDto
                {
                    Amount = resolved.NetAmount,
                    AmountFormula = e.AmountFormula,
                    CalculationNote = e.CalculationNote,
                    Currency = e.Currency,
                    Category = e.Category,
                    Merchant = e.Merchant,
                    Description = resolved.Description,
                    BucketHint = e.BucketHint,
                    OccurredDate = e.OccurredDate
                };

                normalizedExpenses.Add(_rules.NormalizeExpense(expenseToNormalize, payload.Confidence, userTz));
            }

            var validHabits = payload.Habits
                .Where(h => !string.IsNullOrWhiteSpace(h.Name) && h.Value > 0)
                .ToList();

            var combinedClarification = clarificationNotes.Count > 0
                ? string.Join(" ", clarificationNotes.Distinct(StringComparer.Ordinal))
                : null;

            var finalStatus = payload.Confidence < 0.70 || hasLlmClarification || needsClarification
                ? "needs_review"
                : "completed";

            // 3. Atomic write: expenses + habits + habit_logs + inbound_messages update
            await using var tx = await conn.BeginTransactionAsync(ct);

            foreach (var exp in normalizedExpenses)
            {
                await conn.ExecuteAsync(
                    """
                    INSERT INTO public.expenses
                        (user_id, source_message_id, amount, currency, bucket, category, merchant, description, occurred_at, is_verified)
                    VALUES
                        (@UserId, @SourceMessageId, @Amount, @Currency, @Bucket, @Category, @Merchant, @Description, @OccurredAt, @IsVerified);
                    """,
                    new
                    {
                        UserId = user.Id,
                        SourceMessageId = messageId,
                        exp.Amount,
                        exp.Currency,
                        exp.Bucket,
                        exp.Category,
                        exp.Merchant,
                        exp.Description,
                        exp.OccurredAt,
                        exp.IsVerified
                    },
                    tx);
            }

            var todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, userTz).DateTime);

            foreach (var habit in validHabits)
            {
                var habitName = habit.Name.Trim();
                var unit = string.IsNullOrWhiteSpace(habit.Unit) ? "count" : habit.Unit.Trim().ToLowerInvariant();

                var habitId = await conn.ExecuteScalarAsync<Guid>(
                    """
                    INSERT INTO public.habits (user_id, name, unit)
                    VALUES (@UserId, @Name, @Unit)
                    ON CONFLICT (user_id, name) DO UPDATE SET is_active = TRUE
                    RETURNING id;
                    """,
                    new { UserId = user.Id, Name = habitName, Unit = unit },
                    tx);

                var loggedDate = ParseDateOrDefault(habit.LoggedDate, todayLocal);

                await conn.ExecuteAsync(
                    """
                    INSERT INTO public.habit_logs
                        (user_id, habit_id, source_message_id, value, logged_date, notes)
                    VALUES
                        (@UserId, @HabitId, @SourceMessageId, @Value, CAST(@LoggedDate AS date), @Notes);
                    """,
                    new
                    {
                        UserId = user.Id,
                        HabitId = habitId,
                        SourceMessageId = messageId,
                        habit.Value,
                        LoggedDate = loggedDate.ToDateTime(TimeOnly.MinValue),
                        Notes = string.IsNullOrWhiteSpace(habit.Notes) ? null : habit.Notes.Trim()
                    },
                    tx);
            }

            await conn.ExecuteAsync(
                """
                UPDATE public.inbound_messages
                SET llm_raw_output = CAST(@LlmRawOutput AS jsonb),
                    status = @Status,
                    processed_at = NOW()
                WHERE id = @Id AND user_id = @UserId;
                """,
                new { Id = messageId, UserId = user.Id, LlmRawOutput = extraction.RawJson, Status = finalStatus },
                tx);

            await tx.CommitAsync(ct);

            var budgetSnapshot = await LoadMonthlyBudgetSnapshotAsync(conn, user);

            return new IngestionResult(
                InboundMessageId: messageId,
                WasDuplicate: false,
                Status: finalStatus,
                Transcript: transcript,
                Confidence: payload.Confidence,
                ClarificationNeeded: combinedClarification,
                SavedExpenses: normalizedExpenses,
                SavedHabits: validHabits,
                MonthlyBudgetSnapshot: budgetSnapshot);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ingestion failed for inbound message {MessageId}", messageId);
            await conn.ExecuteAsync(
                """
                UPDATE public.inbound_messages
                SET status = 'failed', error_detail = @ErrorDetail, processed_at = NOW()
                WHERE id = @Id AND user_id = @UserId;
                """,
                new { Id = messageId, UserId = user.Id, ErrorDetail = ex.Message });
            throw;
        }
    }

    private async Task<IReadOnlyList<BucketSnapshot>> LoadMonthlyBudgetSnapshotAsync(
        NpgsqlConnection conn,
        UserRecord user)
    {
        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        var tz = ResolveTimeZone(user.Timezone);
        var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var monthStartLocal = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var monthStartUtc = new DateTimeOffset(monthStartLocal, tz.GetUtcOffset(monthStartLocal)).ToUniversalTime();

        var totals = await conn.QueryAsync<(string Bucket, decimal Total)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId AND occurred_at >= @MonthStartUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, MonthStartUtc = monthStartUtc });

        var spentByBucket = totals.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        return _rules.ComputeMonthlyBudget(profile, spentByBucket);
    }

    private static AmountResolution ResolveExpenseAmount(
        decimal? fallbackAmount,
        string? amountFormula,
        string? rawDescription,
        string? itemLabel,
        bool hasExistingClarification)
    {
        var label = string.IsNullOrWhiteSpace(itemLabel) ? "that expense" : itemLabel.Trim();
        var trimmedFormula = amountFormula?.Trim();

        if (!string.IsNullOrWhiteSpace(trimmedFormula))
        {
            if (!SafeArithmeticEvaluator.TryEvaluate(trimmedFormula, out var evaluated, out var evalError))
            {
                return new AmountResolution(
                    AmountOutcome.NeedsClarification,
                    0m,
                    rawDescription,
                    $"Couldn't calculate {label} from '{trimmedFormula}' ({evalError}). Please reply with your net amount.");
            }

            if (evaluated < 0m)
            {
                return new AmountResolution(
                    AmountOutcome.NeedsClarification,
                    0m,
                    rawDescription,
                    $"'{trimmedFormula}' evaluates to {evaluated:0.##} for {label} (more received than spent). Please confirm your net share.");
            }

            if (evaluated == 0m)
            {
                return new AmountResolution(
                    AmountOutcome.Skip,
                    0m,
                    rawDescription,
                    $"Net expense for {label} is 0 ({trimmedFormula}) — nothing logged.");
            }

            var hasOperator = trimmedFormula.IndexOfAny(['+', '-', '*', '/']) >= 0;
            var finalDescription = hasOperator
                ? string.IsNullOrWhiteSpace(rawDescription)
                    ? $"({trimmedFormula})"
                    : $"{rawDescription.Trim()} ({trimmedFormula})"
                : rawDescription?.Trim();

            return new AmountResolution(AmountOutcome.Log, evaluated, finalDescription, null);
        }

        if (fallbackAmount is > 0m)
        {
            var rounded = Math.Round(fallbackAmount.Value, 2, MidpointRounding.AwayFromZero);
            return new AmountResolution(AmountOutcome.Log, rounded, rawDescription?.Trim(), null);
        }

        return new AmountResolution(
            AmountOutcome.NeedsClarification,
            0m,
            rawDescription,
            hasExistingClarification
                ? null
                : $"Please specify the amount or headcount for {label} so I can log your share.");
    }

    private static DateOnly ParseDateOrDefault(string? isoDate, DateOnly fallback)
    {
        if (!string.IsNullOrWhiteSpace(isoDate) &&
            DateOnly.TryParseExact(isoDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }

    private enum AmountOutcome
    {
        Log,
        Skip,
        NeedsClarification
    }

    private sealed record AmountResolution(
        AmountOutcome Outcome,
        decimal NetAmount,
        string? Description,
        string? Note);
}