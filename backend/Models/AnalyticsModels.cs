using System.Text.Json.Serialization;

namespace VoiceTracker.Api.Models;

public sealed record AnalyticsQueryRequest(string Question);

public sealed record SqlValidationResult(
    bool IsValid,
    string? SanitizedSql,
    string? RejectionReason);

public sealed class GeneratedSqlPayload
{
    [JsonPropertyName("canAnswer")]
    public bool CanAnswer { get; set; }

    [JsonPropertyName("sql")]
    public string? Sql { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

public sealed record AnalyticsQueryResponse(
    string Question,
    string Answer,
    string? ExecutedSql,
    string Status,
    int RowCount,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    long ElapsedMs);