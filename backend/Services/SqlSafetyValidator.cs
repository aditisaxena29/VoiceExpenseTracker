using System.Text.RegularExpressions;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface ISqlSafetyValidator
{
    SqlValidationResult Validate(string? rawSql, IReadOnlySet<string> allowedViews);
}

public sealed class SqlSafetyValidator : ISqlSafetyValidator
{
    private const int MaxRowLimit = 100;

    private static readonly Regex LeadingSelectOrWith = new(
        @"^\s*(SELECT|WITH)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ForbiddenKeywords = new(
        @"\b(INSERT|UPDATE|DELETE|DROP|ALTER|TRUNCATE|CREATE|GRANT|REVOKE|EXECUTE|EXEC|CALL|COPY|SET|RESET|SHOW|DO|LOCK|VACUUM|MERGE|INTO|EXPLAIN|ANALYZE|PREPARE|DEALLOCATE|LISTEN|NOTIFY|PG_SLEEP|PG_READ_FILE|PG_LS_DIR|DBLINK|LO_IMPORT|LO_EXPORT|PG_CATALOG|INFORMATION_SCHEMA)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ForbiddenBaseTables = new(
        @"\b(users|inbound_messages|sql_query_audit|expenses|habits|habit_logs|budget_profiles)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LimitClauseRegex = new(
        @"\bLIMIT\s+(\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public SqlValidationResult Validate(string? rawSql, IReadOnlySet<string> allowedViews)
    {
        if (string.IsNullOrWhiteSpace(rawSql))
            return new SqlValidationResult(false, null, "Generated SQL was empty.");

        // Strip markdown code fences if the model ever wraps SQL despite JSON mode
        var sql = rawSql.Trim();
        if (sql.StartsWith("```", StringComparison.Ordinal))
        {
            sql = Regex.Replace(sql, @"^```(?:sql)?\s*|\s*```$", "", RegexOptions.IgnoreCase).Trim();
        }

        // Allow at most one optional trailing semicolon; reject any embedded semicolons
        sql = sql.TrimEnd(';').Trim();
        if (sql.Contains(';'))
            return new SqlValidationResult(false, null, "Multiple SQL statements are not allowed.");

        // Block SQL comments used to smuggle payloads
        if (sql.Contains("--", StringComparison.Ordinal) ||
            sql.Contains("/*", StringComparison.Ordinal) ||
            sql.Contains("*/", StringComparison.Ordinal))
        {
            return new SqlValidationResult(false, null, "SQL comments are not allowed.");
        }

        if (!LeadingSelectOrWith.IsMatch(sql))
            return new SqlValidationResult(false, null, "Only SELECT or WITH read-only queries are allowed.");

        var keywordMatch = ForbiddenKeywords.Match(sql);
        if (keywordMatch.Success)
            return new SqlValidationResult(false, null, $"Forbidden SQL keyword detected: '{keywordMatch.Value}'.");

        var baseTableMatch = ForbiddenBaseTables.Match(sql);
        if (baseTableMatch.Success)
            return new SqlValidationResult(false, null, $"Direct access to base table '{baseTableMatch.Value}' is blocked; use v_* views only.");

        if (allowedViews.Count == 0)
            return new SqlValidationResult(false, null, "No allowed read-only views are available for text_to_sql_reader.");

        var referencesAllowedView = allowedViews.Any(view =>
            Regex.IsMatch(sql, $@"\b{Regex.Escape(view)}\b", RegexOptions.IgnoreCase));

        if (!referencesAllowedView)
            return new SqlValidationResult(false, null, "Query must target at least one permitted v_* analytics view.");

        // Enforce row limit ceiling
        var limitMatch = LimitClauseRegex.Match(sql);
        if (limitMatch.Success)
        {
            if (!int.TryParse(limitMatch.Groups[1].Value, out var requestedLimit) || requestedLimit > MaxRowLimit)
            {
                sql = LimitClauseRegex.Replace(sql, $"LIMIT {MaxRowLimit}");
            }
        }
        else
        {
            sql = $"{sql} LIMIT {MaxRowLimit}";
        }

        return new SqlValidationResult(true, sql, null);
    }
}