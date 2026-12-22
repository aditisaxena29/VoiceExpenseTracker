using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface ITextToSqlService
{
    Task<AnalyticsQueryResponse> AskForUserAsync(
        Guid userId,
        string question,
        CancellationToken ct = default);

    Task<AnalyticsQueryResponse> AskAsync(
        string question,
        long? telegramChatId = null,
        CancellationToken ct = default);
}

public sealed class TextToSqlService : ITextToSqlService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<HttpStatusCode> TransientCodes =
    [
        HttpStatusCode.TooManyRequests,
        HttpStatusCode.InternalServerError,
        HttpStatusCode.BadGateway,
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.GatewayTimeout
    ];

    private readonly HttpClient _http;
    private readonly IDbConnectionFactory _db;
    private readonly ISqlSafetyValidator _validator;
    private readonly ILogger<TextToSqlService> _logger;
    private readonly string[] _models;

    private readonly SemaphoreSlim _schemaLock = new(1, 1);
    private CachedViewSchema? _cachedSchema;

    public TextToSqlService(
        HttpClient http,
        IDbConnectionFactory db,
        ISqlSafetyValidator validator,
        IConfiguration config,
        ILogger<TextToSqlService> logger)
    {
        _http = http;
        _db = db;
        _validator = validator;
        _logger = logger;

        var primary = config["Gemini:Model"] ?? "gemini-3.5-flash-lite";
        _models = new[] { primary, "gemini-3.1-flash-lite", "gemini-3.6-flash" }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<AnalyticsQueryResponse> AskForUserAsync(
        Guid userId,
        string question,
        CancellationToken ct = default)
    {
        await using var appConn = await _db.OpenAppConnectionAsync(ct);
        var user = await appConn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE id = @UserId;",
            new { UserId = userId })
            ?? throw new UnauthorizedAccessException("User profile not found for authenticated account.");

        return await AskCoreAsync(appConn, user, question, ct);
    }

    public async Task<AnalyticsQueryResponse> AskAsync(
        string question,
        long? telegramChatId = null,
        CancellationToken ct = default)
    {
        if (telegramChatId is null)
            throw new InvalidOperationException("telegramChatId is required; use AskForUserAsync for authenticated web requests.");

        await using var appConn = await _db.OpenAppConnectionAsync(ct);
        var user = await appConn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
            new { ChatId = telegramChatId.Value });

        if (user is null)
        {
            return new AnalyticsQueryResponse(
                Question: question,
                Answer: "This Telegram account is not linked to a LedgerMate user yet. Sign in on LedgerMate Web and connect Telegram in Settings.",
                ExecutedSql: null,
                Status: "rejected",
                RowCount: 0,
                Rows: [],
                ElapsedMs: 0);
        }

        return await AskCoreAsync(appConn, user, question, ct);
    }

    private async Task<AnalyticsQueryResponse> AskCoreAsync(
        NpgsqlConnection appConn,
        UserRecord user,
        string question,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var schema = await GetViewSchemaAsync(ct);
        if (schema.AllowedViews.Count == 0)
            throw new InvalidOperationException("text_to_sql_reader has no accessible public.v_* views.");

        // 1. Generate SQL via Gemini Structured Output
        var sqlDraft = await GenerateSqlAsync(question, user.Timezone, schema.SchemaPrompt, ct);

        if (!sqlDraft.CanAnswer || string.IsNullOrWhiteSpace(sqlDraft.Sql))
        {
            sw.Stop();
            var refusal = string.IsNullOrWhiteSpace(sqlDraft.Reason)
                ? "I can only answer read-only questions about your tracked expenses, habits, and budget."
                : sqlDraft.Reason.Trim();

            await TryWriteAuditAsync(appConn, user.Id, question, sqlDraft.Sql, "rejected", 0, sw.ElapsedMilliseconds, refusal);
            return new AnalyticsQueryResponse(question, refusal, null, "rejected", 0, [], sw.ElapsedMilliseconds);
        }

        // 2. Enforce C# SQL safety guardrails
        var validation = _validator.Validate(sqlDraft.Sql, schema.AllowedViews);
        if (!validation.IsValid || string.IsNullOrWhiteSpace(validation.SanitizedSql))
        {
            sw.Stop();
            _logger.LogWarning("Blocked unsafe generated SQL for user {UserId}: {Reason} | SQL: {Sql}",
                user.Id, validation.RejectionReason, sqlDraft.Sql);

            await TryWriteAuditAsync(appConn, user.Id, question, sqlDraft.Sql, "blocked", 0, sw.ElapsedMilliseconds, validation.RejectionReason);
            return new AnalyticsQueryResponse(
                Question: question,
                Answer: $"Query blocked by safety guardrails: {validation.RejectionReason}",
                ExecutedSql: null,
                Status: "blocked",
                RowCount: 0,
                Rows: [],
                ElapsedMs: sw.ElapsedMilliseconds);
        }

        var safeSql = validation.SanitizedSql;

        // 3. Execute on restricted text_to_sql_reader role inside a READ ONLY + RLS-scoped transaction
        List<Dictionary<string, object?>> rows;
        try
        {
            rows = await ExecuteScopedReadOnlyQueryAsync(safeSql, user.Id, ct);
        }
        catch (PostgresException pgEx)
        {
            sw.Stop();
            _logger.LogWarning(pgEx, "Read-only SQL execution failed ({SqlState}) for SQL: {Sql}", pgEx.SqlState, safeSql);
            await TryWriteAuditAsync(appConn, user.Id, question, safeSql, "error", 0, sw.ElapsedMilliseconds, pgEx.MessageText);

            return new AnalyticsQueryResponse(
                Question: question,
                Answer: $"Could not execute analytics query safely ({pgEx.SqlState}): {pgEx.MessageText}",
                ExecutedSql: safeSql,
                Status: "error",
                RowCount: 0,
                Rows: [],
                ElapsedMs: sw.ElapsedMilliseconds);
        }

        // 4. Turn exact database rows into a concise natural-language answer
        var answer = await SummarizeRowsAsync(question, rows, user.Currency, ct);

        sw.Stop();
        await TryWriteAuditAsync(appConn, user.Id, question, safeSql, "completed", rows.Count, sw.ElapsedMilliseconds, null);

        return new AnalyticsQueryResponse(
            Question: question,
            Answer: answer,
            ExecutedSql: safeSql,
            Status: "completed",
            RowCount: rows.Count,
            Rows: rows,
            ElapsedMs: sw.ElapsedMilliseconds);
    }

    private async Task<List<Dictionary<string, object?>>> ExecuteScopedReadOnlyQueryAsync(
        string sql,
        Guid userId,
        CancellationToken ct)
    {
        await using var roConn = await _db.OpenReadOnlyConnectionAsync(ct);
        await using var tx = await roConn.BeginTransactionAsync(ct);

        await roConn.ExecuteAsync("SET LOCAL TRANSACTION READ ONLY;", transaction: tx);
        await roConn.ExecuteAsync("SET LOCAL statement_timeout = '5000';", transaction: tx);
        await roConn.ExecuteAsync(
            "SELECT set_config('app.current_user_id', @UserId, true);",
            new { UserId = userId.ToString() },
            transaction: tx);

        var rawRows = await roConn.QueryAsync(new CommandDefinition(sql, transaction: tx, cancellationToken: ct));

        var results = new List<Dictionary<string, object?>>();
        foreach (var row in rawRows)
        {
            if (row is IDictionary<string, object?> dict)
            {
                results.Add(new Dictionary<string, object?>(dict, StringComparer.OrdinalIgnoreCase));
            }
            if (results.Count >= 100)
                break;
        }

        await tx.CommitAsync(ct);
        return results;
    }

    private async Task<GeneratedSqlPayload> GenerateSqlAsync(
        string question,
        string timezoneId,
        string schemaPrompt,
        CancellationToken ct)
    {
        var tz = ResolveTimeZone(timezoneId);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);

        var systemPrompt = $$"""
            You are a strict PostgreSQL analytics query generator for a personal finance and habit tracker.
            Today's date in user timezone ({{timezoneId}}) is {{localNow:yyyy-MM-dd}} ({{localNow:dddd}}).

            Available READ-ONLY views (use ONLY these exact view and column names):
            {{schemaPrompt}}

            Security & SQL rules:
            - Generate a single PostgreSQL SELECT (or WITH ... SELECT) query. No semicolons, no comments, no writes.
            - Row-Level Security (RLS) automatically scopes all rows to the current user. Do NOT filter by user_id and do NOT query public.users or any base table.
            - Use ILIKE for case-insensitive text matching on merchant, category, description, or habit names.
            - Use AT TIME ZONE '{{timezoneId}}' when grouping or filtering timestamptz columns by local date/month.
            - Always use COALESCE(SUM(...), 0) for totals so empty periods return 0 instead of NULL.
            - Include LIMIT 100 on non-aggregated listings.
            - If the user asks to modify/delete data, inspect system tables, view other users' data, or asks something unanswerable from these views, set canAnswer = false and explain briefly in reason.
            """;

        var requestBody = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = question } } } },
            generationConfig = new
            {
                temperature = 0.0,
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        canAnswer = new { type = "BOOLEAN" },
                        sql = new { type = "STRING", nullable = true },
                        reason = new { type = "STRING", nullable = true }
                    },
                    required = new[] { "canAnswer" }
                }
            }
        };

        var rawBody = await SendWithFallbackAsync(JsonSerializer.Serialize(requestBody), ct);
        var text = ExtractModelText(rawBody);
        return JsonSerializer.Deserialize<GeneratedSqlPayload>(text, JsonOptions)
            ?? throw new InvalidOperationException("Gemini returned an unparseable SQL generation payload.");
    }

    private async Task<string> SummarizeRowsAsync(
        string question,
        IReadOnlyList<Dictionary<string, object?>> rows,
        string currency,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return "No matching records were found for that query.";

        var rowsJson = JsonSerializer.Serialize(rows.Take(30));
        var systemPrompt = $"""
            You summarize PostgreSQL query results for a personal finance and habit tracker.
            Rules:
            - Answer concisely in 1 to 3 sentences (or compact bullet points if listing multiple items).
            - Use ONLY the exact numbers returned in the JSON rows. Never invent or recalculate figures not present in the rows.
            - Format monetary values in {currency} (use ₹ for INR).
            - Do not mention SQL, views, or database internals unless asked.
            """;

        var userPrompt = $"Question: {question}\nRows ({rows.Count} total): {rowsJson}";

        var requestBody = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = userPrompt } } } },
            generationConfig = new { temperature = 0.0 }
        };

        var rawBody = await SendWithFallbackAsync(JsonSerializer.Serialize(requestBody), ct);
        return ExtractModelText(rawBody);
    }

    private async Task<CachedViewSchema> GetViewSchemaAsync(CancellationToken ct)
    {
        if (_cachedSchema is not null)
            return _cachedSchema;

        await _schemaLock.WaitAsync(ct);
        try
        {
            if (_cachedSchema is not null)
                return _cachedSchema;

            await using var roConn = await _db.OpenReadOnlyConnectionAsync(ct);
            var columns = (await roConn.QueryAsync<(string TableName, string ColumnName, string DataType)>(
                """
                SELECT table_name, column_name, data_type
                FROM information_schema.columns
                WHERE table_schema = 'public' AND table_name LIKE 'v_%'
                ORDER BY table_name, ordinal_position;
                """)).ToList();

            var allowedViews = new HashSet<string>(
                columns.Select(c => c.TableName),
                StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            foreach (var group in columns.GroupBy(c => c.TableName))
            {
                var cols = string.Join(", ", group.Select(c => $"{c.ColumnName} ({c.DataType})"));
                sb.AppendLine($"- {group.Key}: {cols}");
            }

            _cachedSchema = new CachedViewSchema(allowedViews, sb.ToString());
            return _cachedSchema;
        }
        finally
        {
            _schemaLock.Release();
        }
    }

    private async Task TryWriteAuditAsync(
        NpgsqlConnection appConn,
        Guid userId,
        string question,
        string? sql,
        string status,
        int rowCount,
        long elapsedMs,
        string? errorDetail)
    {
        try
        {
            var wasBlocked = status is "blocked" or "rejected";
            var blockReason = string.IsNullOrWhiteSpace(errorDetail)
                ? (wasBlocked ? status : null)
                : errorDetail;

            await appConn.ExecuteAsync(
                """
                INSERT INTO public.sql_query_audit
                    (user_id, natural_question, generated_sql, was_blocked, block_reason, execution_ms, row_count)
                VALUES
                    (@UserId, @NaturalQuestion, @GeneratedSql, @WasBlocked, @BlockReason, @ExecutionMs, @RowCount);
                """,
                new
                {
                    UserId = userId,
                    NaturalQuestion = question,
                    GeneratedSql = sql ?? string.Empty,
                    WasBlocked = wasBlocked,
                    BlockReason = blockReason,
                    ExecutionMs = (int)elapsedMs,
                    RowCount = rowCount
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not write row to public.sql_query_audit.");
        }
    }

    private async Task<string> SendWithFallbackAsync(string jsonPayload, CancellationToken ct)
    {
        Exception? lastError = null;

        foreach (var model in _models)
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync($"models/{model}:generateContent", content, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode)
                    return body;

                lastError = new HttpRequestException($"Gemini analytics call failed on {model} ({(int)response.StatusCode}): {body}");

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

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }

    private sealed record CachedViewSchema(HashSet<string> AllowedViews, string SchemaPrompt);
}