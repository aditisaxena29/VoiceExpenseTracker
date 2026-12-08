using System.Diagnostics;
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

    private readonly HttpClient _http;
    private readonly string _model;
    private readonly ILogger<GeminiExtractionService> _logger;

    public GeminiExtractionService(
        HttpClient http,
        IConfiguration config,
        ILogger<GeminiExtractionService> logger)
    {
        _http = http;
        _model = config["Gemini:Model"] ?? "gemini-2.5-flash";
        _logger = logger;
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
        using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync($"models/{_model}:generateContent", content, ct);
        var rawResponseBody = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("Gemini API error {StatusCode}: {Body}", (int)response.StatusCode, rawResponseBody);
            throw new HttpRequestException($"Gemini extraction failed ({(int)response.StatusCode}): {rawResponseBody}");
        }

        sw.Stop();
        var modelText = ExtractModelText(rawResponseBody);
        var parsed = JsonSerializer.Deserialize<ExtractionPayload>(modelText, JsonOptions)
            ?? throw new InvalidOperationException("Gemini returned an unparseable JSON extraction payload.");

        return new ExtractionOutcome(parsed, modelText, sw.ElapsedMilliseconds);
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
                        amount = new { type = "NUMBER" },
                        currency = new { type = "STRING" },
                        category = new { type = "STRING" },
                        merchant = new { type = "STRING", nullable = true },
                        description = new { type = "STRING", nullable = true },
                        bucketHint = new { type = "STRING", @enum = new[] { "needs", "wants", "invest" } },
                        occurredDate = new { type = "STRING", nullable = true }
                    },
                    required = new[] { "amount", "currency", "category", "bucketHint" }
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