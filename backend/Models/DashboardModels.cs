namespace VoiceTracker.Api.Models;

public sealed class ExpenseItemDto
{
    public Guid Id { get; set; }
    public decimal Amount { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string? Merchant { get; set; }
    public string? Description { get; set; }
    public DateTime OccurredAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class DailySpendPoint
{
    public DateTime Date { get; set; }
    public decimal Total { get; set; }
    public decimal Needs { get; set; }
    public decimal Wants { get; set; }
    public decimal Invest { get; set; }
}

public sealed record BudgetProfileSummary(
    decimal MonthlyIncome,
    int NeedsPct,
    int WantsPct,
    int InvestPct);

public sealed record DashboardOverviewResponse(
    string Month,
    string Currency,
    string Timezone,
    decimal TotalSpent,
    int TransactionCount,
    BudgetProfileSummary BudgetProfile,
    IReadOnlyList<BucketSnapshot> Buckets,
    IReadOnlyList<CategorySpendRow> Categories,
    IReadOnlyList<DailySpendPoint> DailyTrend,
    IReadOnlyList<ExpenseItemDto> RecentExpenses,
    IReadOnlyList<HabitStatusDto> Habits);

public sealed record PagedExpensesResponse(
    int TotalCount,
    int Limit,
    int Offset,
    decimal FilteredTotal,
    IReadOnlyList<ExpenseItemDto> Items);

public sealed class HabitDefinitionRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal TargetValue { get; set; }
    public string Cadence { get; set; } = "daily";
    public bool IsActive { get; set; }
}

public sealed class HabitLogPoint
{
    public Guid Id { get; set; }
    public Guid HabitId { get; set; }
    public decimal Value { get; set; }
    public DateTime LoggedDate { get; set; }
}

public sealed record HabitStatusDto(
    Guid Id,
    string Name,
    string Unit,
    decimal TargetValue,
    string Cadence,
    decimal WindowTotal,
    int DaysLogged,
    int CurrentStreakDays,
    decimal CompletionPct,
    IReadOnlyList<HabitLogPoint> RecentLogs);

public sealed record UpdateExpenseRequest(
    decimal Amount,
    string Category,
    string Bucket,
    string? Merchant,
    string? Description,
    DateTimeOffset OccurredAt);

public sealed record CreateHabitRequest(
    string Name,
    string Unit,
    decimal TargetValue,
    string Cadence = "daily");

public sealed record UpdateHabitRequest(
    string Name,
    string Unit,
    decimal TargetValue,
    string Cadence,
    bool IsActive = true);

public sealed record LogHabitRequest(
    decimal Value,
    DateOnly? LoggedDate = null);

public sealed record UpdateBudgetProfileRequest(
    decimal MonthlyIncome,
    int NeedsPct,
    int WantsPct,
    int InvestPct);