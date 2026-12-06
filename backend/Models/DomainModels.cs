namespace VoiceTracker.Api.Models;

public sealed class UserRecord
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long? TelegramChatId { get; set; }
    public string Currency { get; set; } = "INR";
    public string Timezone { get; set; } = "Asia/Kolkata";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class BudgetProfileRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public decimal MonthlyIncome { get; set; }
    public short NeedsPct { get; set; } = 50;
    public short WantsPct { get; set; } = 30;
    public short InvestPct { get; set; } = 20;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class InboundMessageRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string ExternalMessageId { get; set; } = string.Empty;
    public string MessageType { get; set; } = string.Empty;
    public string? Transcript { get; set; }
    public string? LlmRawOutput { get; set; }
    public string Status { get; set; } = "received";
    public string? ErrorDetail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
}

public sealed class ExpenseRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? SourceMessageId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "INR";
    public string Bucket { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? Merchant { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public bool IsVerified { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class HabitRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = "count";
    public decimal TargetValue { get; set; } = 1;
    public string Cadence { get; set; } = "daily";
    public bool IsActive { get; set; } = true;
}

public sealed class HabitLogRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid HabitId { get; set; }
    public Guid? SourceMessageId { get; set; }
    public decimal Value { get; set; } = 1;
    public DateOnly LoggedDate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record TranscriptionResult(
    string Transcript,
    string? Language,
    double? DurationSeconds,
    long ElapsedMs);