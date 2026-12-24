using System.Globalization;
using System.Text.RegularExpressions;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface IFinancialRulesEngine
{
    NormalizedExpense NormalizeExpense(ExtractedExpenseDto raw, double overallConfidence, TimeZoneInfo userTz);
    IReadOnlyList<BucketSnapshot> ComputeMonthlyBudget(
        BudgetProfileRecord? profile,
        IReadOnlyDictionary<string, decimal> spentByBucket);
}

public sealed class FinancialRulesEngine : IFinancialRulesEngine
{
    private static readonly Regex InvestRegex = BuildKeywordRegex(
        "sip", "mutual fund", "nifty", "sensex", "zerodha", "groww", "kuvera",
        "ppf", "nps", "epf", "etf", "stock", "stocks", "equity", "gold bond",
        "sgb", "fd", "fixed deposit", "rd", "recurring deposit", "investment", "invest");

    private static readonly Regex NeedsRegex = BuildKeywordRegex(
        "rent", "electricity", "water bill", "gas bill", "broadband", "wifi",
        "internet", "mobile recharge", "groceries", "grocery", "blinkit", "zepto",
        "bigbasket", "instamart", "dmart", "milk", "vegetables", "fruits",
        "pharmacy", "medicine", "doctor", "hospital", "medical", "insurance",
        "emi", "loan", "metro", "bus", "petrol", "diesel", "fuel", "commute",
        "laundry", "maid", "cook", "utilities", "maintenance");

    private static readonly Regex WantsRegex = BuildKeywordRegex(
        "zomato", "swiggy", "dining", "restaurant", "cafe", "coffee", "starbucks",
        "movie", "bookmyshow", "netflix", "spotify", "prime", "myntra", "nykaa",
        "shopping", "clothes", "concert", "bar", "pub", "dessert", "ice cream",
        "dominos", "pizza", "burger", "snacks", "trip", "vacation", "hotel");

    private static readonly HashSet<string> ValidBuckets = new(StringComparer.OrdinalIgnoreCase)
    {
        "needs", "wants", "invest"
    };

    public NormalizedExpense NormalizeExpense(ExtractedExpenseDto raw, double overallConfidence, TimeZoneInfo userTz)
    {
        if (raw.Amount is not > 0m)
            throw new ArgumentOutOfRangeException(nameof(raw.Amount), "Expense amount must be greater than zero.");

        var amount = Math.Round(raw.Amount.Value, 2, MidpointRounding.AwayFromZero);

        var currency = string.IsNullOrWhiteSpace(raw.Currency)
            ? "INR"
            : raw.Currency.Trim().ToUpperInvariant()[..Math.Min(3, raw.Currency.Trim().Length)];

        var category = string.IsNullOrWhiteSpace(raw.Category) ? "Other" : raw.Category.Trim();
        var merchant = string.IsNullOrWhiteSpace(raw.Merchant) ? null : raw.Merchant.Trim();
        var description = string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description.Trim();

        var searchBlob = $"{category} {merchant} {description}";
        var bucket = ResolveBucket(searchBlob, raw.BucketHint);
        var occurredAt = ResolveOccurredAt(raw.OccurredDate, userTz);

        var isVerified = overallConfidence >= 0.70 && !string.IsNullOrWhiteSpace(category);

        return new NormalizedExpense(
            Amount: amount,
            Currency: currency,
            Bucket: bucket,
            Category: category,
            Merchant: merchant,
            Description: description,
            OccurredAt: occurredAt,
            IsVerified: isVerified);
    }

    public IReadOnlyList<BucketSnapshot> ComputeMonthlyBudget(
        BudgetProfileRecord? profile,
        IReadOnlyDictionary<string, decimal> spentByBucket)
    {
        var income = profile?.MonthlyIncome ?? 0m;
        var splits = new (string Bucket, short Pct)[]
        {
            ("needs", profile?.NeedsPct ?? 50),
            ("wants", profile?.WantsPct ?? 30),
            ("invest", profile?.InvestPct ?? 20)
        };

        var results = new List<BucketSnapshot>(3);
        foreach (var (bucket, pct) in splits)
        {
            var budget = Math.Round(income * pct / 100m, 2, MidpointRounding.AwayFromZero);
            var spent = Math.Round(spentByBucket.GetValueOrDefault(bucket, 0m), 2, MidpointRounding.AwayFromZero);
            var remaining = budget - spent;
            var utilPct = budget > 0m
                ? Math.Round((spent / budget) * 100m, 1, MidpointRounding.AwayFromZero)
                : 0m;

            results.Add(new BucketSnapshot(
                Bucket: bucket,
                MonthlyBudget: budget,
                SpentThisMonth: spent,
                Remaining: remaining,
                UtilizationPct: utilPct,
                IsOverBudget: budget > 0m && spent > budget));
        }

        return results;
    }

    private static Regex BuildKeywordRegex(params string[] keywords)
    {
        var pattern = @"\b(" + string.Join("|", keywords.Select(Regex.Escape)) + @")\b";
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    private static string ResolveBucket(string searchBlob, string? llmHint)
    {
        // Deterministic whole-word rules win over LLM hints for known merchants/categories
        if (InvestRegex.IsMatch(searchBlob))
            return "invest";

        if (NeedsRegex.IsMatch(searchBlob))
            return "needs";

        if (WantsRegex.IsMatch(searchBlob))
            return "wants";

        if (!string.IsNullOrWhiteSpace(llmHint) && ValidBuckets.Contains(llmHint.Trim()))
            return llmHint.Trim().ToLowerInvariant();

        return "wants";
    }

    private static DateTimeOffset ResolveOccurredAt(string? isoDate, TimeZoneInfo userTz)
    {
        var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, userTz);
        if (!string.IsNullOrWhiteSpace(isoDate) &&
            DateOnly.TryParseExact(isoDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            // Keep current time-of-day if today, otherwise noon local time
            var time = parsedDate == DateOnly.FromDateTime(nowLocal.DateTime)
                ? TimeOnly.FromDateTime(nowLocal.DateTime)
                : new TimeOnly(12, 0);

            var localDateTime = parsedDate.ToDateTime(time, DateTimeKind.Unspecified);
            var offset = userTz.GetUtcOffset(localDateTime);
            return new DateTimeOffset(localDateTime, offset).ToUniversalTime();
        }

        return DateTimeOffset.UtcNow;
    }
}