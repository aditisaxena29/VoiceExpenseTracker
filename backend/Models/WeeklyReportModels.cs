namespace VoiceTracker.Api.Models;

public sealed class CategorySpendRow
{
    public string Category { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public int TxCount { get; set; }
}

public sealed class HabitWeeklyRow
{
    public string HabitName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal? TargetValue { get; set; }
    public string Cadence { get; set; } = string.Empty;
    public decimal TotalValue { get; set; }
    public int DaysLogged { get; set; }
}

public sealed record WeeklyReportSummary(
    Guid ReportId,
    DateOnly WeekStart,
    DateOnly WeekEnd,
    decimal TotalSpent,
    decimal NeedsSpent,
    decimal WantsSpent,
    decimal InvestSpent,
    decimal HabitCompletionPct,
    string SummaryMarkdown,
    bool EmailSent,
    bool TelegramSent,
    string? DeliveredVia,
    string? EmailError,
    IReadOnlyList<CategorySpendRow> TopCategories,
    IReadOnlyList<HabitWeeklyRow> Habits);

public sealed class WeeklyReportRecord
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTime WeekStart { get; set; }
    public DateTime WeekEnd { get; set; }
    public decimal TotalSpent { get; set; }
    public decimal NeedsSpent { get; set; }
    public decimal WantsSpent { get; set; }
    public decimal InvestSpent { get; set; }
    public decimal HabitCompletionPct { get; set; }
    public string? SummaryMarkdown { get; set; }
    public string? DeliveredVia { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime CreatedAt { get; set; }
}