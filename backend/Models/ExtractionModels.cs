using System.Text.Json.Serialization;

namespace VoiceTracker.Api.Models;

public sealed class ExtractionPayload
{
    [JsonPropertyName("expenses")]
    public List<ExtractedExpenseDto> Expenses { get; set; } = [];

    [JsonPropertyName("habits")]
    public List<ExtractedHabitDto> Habits { get; set; } = [];

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [JsonPropertyName("clarificationNeeded")]
    public string? ClarificationNeeded { get; set; }
}

public sealed class ExtractedExpenseDto
{
    [JsonPropertyName("amount")]
    public decimal? Amount { get; set; }

    [JsonPropertyName("amountFormula")]
    public string? AmountFormula { get; set; }

    [JsonPropertyName("calculationNote")]
    public string? CalculationNote { get; set; }

    [JsonPropertyName("currency")]
    public string? Currency { get; set; }

    [JsonPropertyName("category")]
    public string Category { get; set; } = "Other";

    [JsonPropertyName("merchant")]
    public string? Merchant { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("bucketHint")]
    public string? BucketHint { get; set; }

    [JsonPropertyName("occurredDate")]
    public string? OccurredDate { get; set; } // YYYY-MM-DD
}

public sealed class ExtractedHabitDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("value")]
    public decimal Value { get; set; } = 1;

    [JsonPropertyName("unit")]
    public string Unit { get; set; } = "count";

    [JsonPropertyName("loggedDate")]
    public string? LoggedDate { get; set; } // YYYY-MM-DD

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }
}

public sealed record ExtractionOutcome(
    ExtractionPayload Payload,
    string RawJson,
    long ElapsedMs);

public sealed record NormalizedExpense(
    decimal Amount,
    string Currency,
    string Bucket,
    string Category,
    string? Merchant,
    string? Description,
    DateTimeOffset OccurredAt,
    bool IsVerified);

public sealed record BucketSnapshot(
    string Bucket,
    decimal MonthlyBudget,
    decimal SpentThisMonth,
    decimal Remaining,
    decimal UtilizationPct,
    bool IsOverBudget);

public sealed record IngestTextRequest(
    string Text,
    string? ExternalMessageId = null,
    string Channel = "web_pwa");

public sealed record IngestionResult(
    Guid InboundMessageId,
    bool WasDuplicate,
    string Status,
    string Transcript,
    double Confidence,
    string? ClarificationNeeded,
    IReadOnlyList<NormalizedExpense> SavedExpenses,
    IReadOnlyList<ExtractedHabitDto> SavedHabits,
    IReadOnlyList<BucketSnapshot> MonthlyBudgetSnapshot);