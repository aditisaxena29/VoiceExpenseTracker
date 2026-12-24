using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface IExtractionService
{
    Task<ExtractionOutcome> ExtractAsync(string transcript, string timezoneId, CancellationToken ct = default);
}

public sealed class GeminiExtractionService : IExtractionService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<HttpStatusCode> TransientCodes =
    [
        HttpStatusCode.TooManyRequests,    // 429
        HttpStatusCode.InternalServerError,// 500
        HttpStatusCode.BadGateway,         // 502
        HttpStatusCode.ServiceUnavailable, // 503
        HttpStatusCode.GatewayTimeout      // 504
    ];

    private readonly HttpClient _http;
    private readonly string[] _models;
    private readonly ILogger<GeminiExtractionService> _logger;

    public GeminiExtractionService(
        HttpClient http,
        IConfiguration config,
        ILogger<GeminiExtractionService> logger)
    {
        _http = http;
        _logger = logger;

        var primary = config["Gemini:Model"] ?? "gemini-3.5-flash-lite";
        _models = new[] { primary, "gemini-3.1-flash-lite", "gemini-3.6-flash" }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<ExtractionOutcome> ExtractAsync(
        string transcript,
        string timezoneId,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var tz = ResolveTimeZone(timezoneId);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var todayIso = localNow.ToString("yyyy-MM-dd");

        var systemPrompt = $$"""
            You extract personal expenses and habit logs from casual spoken or typed transcripts (English or Hinglish).
            Today's date in user timezone ({{timezoneId}}) is {{todayIso}} ({{localNow:dddd}}).

            Rules:
            - Extract EVERY expense and EVERY habit mentioned in the transcript.
            - Default currency is INR unless explicitly stated otherwise.
            - Convert spoken numbers ("five hundred", "1.5k") to numeric decimals.
            - Resolve relative dates ("today", "yesterday", "last night") to YYYY-MM-DD using {{todayIso}}.
            - For expenses, set bucketHint to: "needs" (essentials, groceries, bills, rent, commute, health), "wants" (dining, delivery, entertainment, shopping), or "invest" (SIP, mutual funds, stocks, PPF, savings).
            - For habits, normalize the habit name concisely in Title Case (e.g., "Running", "Workout", "Water Intake", "Reading", "Meditation") with numeric value and unit (e.g., "km", "mins", "liters", "pages", "count").
            - Never invent items not present in the transcript. Return empty arrays if none exist.
            - Set confidence between 0.0 and 1.0. If an amount or action is ambiguous, set clarificationNeeded to a brief question.

            Amount calculation rules:
            - Populate amountFormula with a plain arithmetic expression for ONLY the user's own net personal expense, not the full group bill.
            - Use only the original numbers from the message with explicit operators (+, -, *, /, parentheses). Do NOT pre-calculate the result, and do NOT include currency symbols, commas, or '%' signs.
            - Convert percentages and words into standard math: "15% off" -> * (1 - 0.15), "18% GST" -> * 1.18, "split 3 ways" -> / 3, "half" -> / 2.
            - Subtract reimbursements, refunds, or cashback from the total paid (e.g., "Spent 500, got 200 from A and 50 from B" -> "500 - 200 - 50").
            - If multiple items have different splits or reimbursements, emit separate expense items.
            - If a split/share is requested without enough numbers (e.g., "split with friends" with no headcount), set amountFormula and amount to null and ask a short question in clarificationNeeded.
            - For simple single expenses (e.g., "Spent 250 on lunch"), set amountFormula to "250" and leave amount null.
            """;

        var requestBody = new
        {
            system_instruction = new
            {
                parts = new[] { new { text = systemPrompt } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = transcript } }
                }
            },
            generationConfig = new
            {
                temperature = 0.0,
                responseMimeType = "application/json",
                responseSchema = BuildResponseSchema()
            }
        };

        var jsonPayload = JsonSerializer.Serialize(requestBody);
        var rawResponseBody = await SendWithFallbackAsync(jsonPayload, ct);

        sw.Stop();
        var modelText = ExtractModelText(rawResponseBody);
        var parsed = JsonSerializer.Deserialize<ExtractionPayload>(modelText, JsonOptions)
            ?? throw new InvalidOperationException("Gemini returned an unparseable JSON extraction payload.");

        return new ExtractionOutcome(parsed, modelText, sw.ElapsedMilliseconds);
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
                {
                    if (model != _models[0] || attempt > 1)
                        _logger.LogInformation("Gemini extraction succeeded on {Model} (attempt {Attempt}).", model, attempt);
                    return body;
                }

                lastError = new HttpRequestException($"Gemini extraction failed on {model} ({(int)response.StatusCode}): {body}");

                // Retry transient overload/rate-limit once with backoff before failing over to next model
                if (TransientCodes.Contains(response.StatusCode))
                {
                    _logger.LogWarning("Gemini transient {StatusCode} on {Model} (attempt {Attempt}).", (int)response.StatusCode, model, attempt);
                    if (attempt == 1)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(1200), ct);
                        continue;
                    }
                    break; // Move to fallback model
                }

                // If a fallback model isn't available on this key (404), skip to next model; otherwise fail fast
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    _logger.LogWarning("Gemini model {Model} returned 404; trying next fallback.", model);
                    break;
                }

                _logger.LogError("Gemini non-retryable error {StatusCode} on {Model}: {Body}", (int)response.StatusCode, model, body);
                throw lastError;
            }
        }

        throw lastError ?? new InvalidOperationException("All Gemini extraction models failed.");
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

        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Gemini response contained empty candidate text.");

        return text.Trim();
    }

    private static object BuildResponseSchema() => new
    {
        type = "OBJECT",
        properties = new
        {
            expenses = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        amount = new
                        {
                            type = "NUMBER",
                            nullable = true,
                            description = "Optional fallback plain numeric amount. Leave null when amountFormula is provided or when required numbers are missing."
                        },
                        amountFormula = new
                        {
                            type = "STRING",
                            nullable = true,
                            description = "Plain arithmetic expression for ONLY the user's net personal expense using only digits, '.', '+', '-', '*', '/', '(', ')'. No commas, currency symbols, or '%' signs. Null if required numbers (like headcount) are missing."
                        },
                        calculationNote = new
                        {
                            type = "STRING",
                            nullable = true,
                            description = "Short human-readable explanation of amountFormula, e.g. 'Paid 500 minus 200 (A) minus 50 (B)'."
                        },
                        currency = new { type = "STRING" },
                        category = new { type = "STRING" },
                        merchant = new { type = "STRING", nullable = true },
                        description = new { type = "STRING", nullable = true },
                        bucketHint = new { type = "STRING", @enum = new[] { "needs", "wants", "invest" } },
                        occurredDate = new { type = "STRING", nullable = true }
                    },
                    required = new[] { "currency", "category", "bucketHint" }
                }
            },
            habits = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        name = new { type = "STRING" },
                        value = new { type = "NUMBER" },
                        unit = new { type = "STRING" },
                        loggedDate = new { type = "STRING", nullable = true },
                        notes = new { type = "STRING", nullable = true }
                    },
                    required = new[] { "name", "value", "unit" }
                }
            },
            confidence = new { type = "NUMBER" },
            clarificationNeeded = new { type = "STRING", nullable = true }
        },
        required = new[] { "expenses", "habits", "confidence" }
    };

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }
}