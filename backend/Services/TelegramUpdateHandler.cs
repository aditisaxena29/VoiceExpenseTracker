using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface ITelegramUpdateHandler
{
    Task HandleUpdateAsync(TelegramUpdate update, CancellationToken ct = default);
}

public sealed class TelegramUpdateHandler : ITelegramUpdateHandler
{
    private static readonly Regex QuestionStarterRegex = new(
        @"^(how\s+(much|many|often|long)|what('?s|\s+is|\s+are|\s+was|\s+were|\s+did)|show(\s+me)?|list|break\s*down|compare|which|where\s+did|did\s+i|give\s+me|tell\s+me|total\s+(spent|spending|expenses|distance|km)|summary|analyze)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MarkdownBoldRegex = new(
        @"\*\*(.+?)\*\*",
        RegexOptions.Compiled);

    private readonly ITelegramBotClient _telegram;
    private readonly ITranscriptionService _transcription;
    private readonly IVoiceIngestionService _ingestion;
    private readonly ITextToSqlService _analytics;
    private readonly IDbConnectionFactory _db;
    private readonly IFinancialRulesEngine _rules;
    private readonly IConfiguration _config;
    private readonly ILogger<TelegramUpdateHandler> _logger;

    public TelegramUpdateHandler(
        ITelegramBotClient telegram,
        ITranscriptionService transcription,
        IVoiceIngestionService ingestion,
        ITextToSqlService analytics,
        IDbConnectionFactory db,
        IFinancialRulesEngine rules,
        IConfiguration config,
        ILogger<TelegramUpdateHandler> logger)
    {
        _telegram = telegram;
        _transcription = transcription;
        _ingestion = ingestion;
        _analytics = analytics;
        _db = db;
        _rules = rules;
        _config = config;
        _logger = logger;
    }

    public async Task HandleUpdateAsync(TelegramUpdate update, CancellationToken ct = default)
    {
        var message = update.Message;
        if (message?.Chat is null)
            return;

        var chatId = message.Chat.Id;

        // Enforce single-user allowlist
        if (!long.TryParse(_config["Telegram:AllowedChatId"], out var allowedChatId) || chatId != allowedChatId)
        {
            _logger.LogWarning("Ignored Telegram message from unauthorized chat {ChatId}.", chatId);
            return;
        }

        try
        {
            await _telegram.SendTypingAsync(chatId, ct);

            // 1. Handle Voice or Audio messages
            if (message.Voice is not null || message.Audio is not null)
            {
                await HandleAudioMessageAsync(message, chatId, ct);
                return;
            }

            // 2. Handle Text messages and slash commands
            var text = (message.Text ?? message.Caption)?.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                await _telegram.SendMessageAsync(
                    chatId,
                    "Send a <b>voice note</b> or <b>text message</b> to log expenses/habits, or ask a question with <code>/ask</code>.",
                    message.MessageId,
                    ct);
                return;
            }

            if (text.StartsWith("/start", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("/help", StringComparison.OrdinalIgnoreCase))
            {
                await _telegram.SendMessageAsync(chatId, BuildHelpMessage(), message.MessageId, ct);
                return;
            }

            if (text.StartsWith("/budget", StringComparison.OrdinalIgnoreCase))
            {
                var budgetReply = await BuildLiveBudgetReplyAsync(chatId, ct);
                await _telegram.SendMessageAsync(chatId, budgetReply, message.MessageId, ct);
                return;
            }

            if (text.StartsWith("/ask", StringComparison.OrdinalIgnoreCase))
            {
                var question = text.Length > 4 ? text[4..].Trim() : string.Empty;
                if (string.IsNullOrWhiteSpace(question))
                {
                    await _telegram.SendMessageAsync(
                        chatId,
                        "Usage: <code>/ask How much did I spend on Swiggy this month?</code>",
                        message.MessageId,
                        ct);
                    return;
                }

                await HandleAnalyticsQuestionAsync(question, chatId, message.MessageId, transcriptHeader: null, ct);
                return;
            }

            // 3. Auto-route natural text between Analytics and Expense/Habit Logging
            if (IsAnalyticsQuestion(text))
            {
                await HandleAnalyticsQuestionAsync(text, chatId, message.MessageId, transcriptHeader: null, ct);
            }
            else
            {
                await HandleIngestionAsync(
                    transcript: text,
                    messageType: "text",
                    externalMessageId: $"tg-{chatId}-{message.MessageId}",
                    chatId: chatId,
                    replyToMessageId: message.MessageId,
                    includeTranscriptHeader: false,
                    ct: ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing Telegram update {UpdateId} (message {MessageId}).",
                update.UpdateId, message.MessageId);

            await _telegram.SendMessageAsync(
                chatId,
                $"⚠️ Something went wrong processing that message: <code>{Encode(ex.Message)}</code>",
                message.MessageId,
                ct);
        }
    }

    private async Task HandleAudioMessageAsync(TelegramMessage message, long chatId, CancellationToken ct)
    {
        var fileId = message.Voice?.FileId ?? message.Audio!.FileId;
        var fallbackName = message.Audio?.FileName ?? "voice.ogg";
        var mimeType = message.Voice?.MimeType ?? message.Audio?.MimeType ?? "audio/ogg";

        await using var audioFile = await _telegram.DownloadFileAsync(fileId, fallbackName, mimeType, ct);
        var transcription = await _transcription.TranscribeAsync(
            audioFile.Stream,
            audioFile.FileName,
            audioFile.ContentType,
            ct);

        if (string.IsNullOrWhiteSpace(transcription.Transcript))
        {
            await _telegram.SendMessageAsync(
                chatId,
                "I couldn't catch any speech in that audio note. Could you try again?",
                message.MessageId,
                ct);
            return;
        }

        if (IsAnalyticsQuestion(transcription.Transcript))
        {
            await HandleAnalyticsQuestionAsync(
                transcription.Transcript,
                chatId,
                message.MessageId,
                transcriptHeader: transcription.Transcript,
                ct);
        }
        else
        {
            await HandleIngestionAsync(
                transcript: transcription.Transcript,
                messageType: "voice",
                externalMessageId: $"tg-{chatId}-{message.MessageId}",
                chatId: chatId,
                replyToMessageId: message.MessageId,
                includeTranscriptHeader: true,
                ct: ct);
        }
    }

    private async Task HandleIngestionAsync(
        string transcript,
        string messageType,
        string externalMessageId,
        long chatId,
        long replyToMessageId,
        bool includeTranscriptHeader,
        CancellationToken ct)
    {
        var result = await _ingestion.IngestTranscriptAsync(
            transcript: transcript,
            channel: "telegram",
            messageType: messageType,
            externalMessageId: externalMessageId,
            telegramChatId: chatId,
            ct: ct);

        // Silent exit if Telegram retried a webhook we already handled
        if (result.WasDuplicate)
            return;

        var sb = new StringBuilder();
        if (includeTranscriptHeader)
        {
            sb.AppendLine($"🎙️ <i>\"{Encode(result.Transcript)}\"</i>");
            sb.AppendLine();
        }

        if (result.SavedExpenses.Count == 0 && result.SavedHabits.Count == 0)
        {
            sb.AppendLine("No expenses or habits were detected in that message.");
            if (!string.IsNullOrWhiteSpace(result.ClarificationNeeded))
            {
                sb.AppendLine($"❓ {Encode(result.ClarificationNeeded)}");
            }
            sb.AppendLine("\nTip: Prefix analytics questions with <code>/ask</code>.");
            await _telegram.SendMessageAsync(chatId, sb.ToString(), replyToMessageId, ct);
            return;
        }

        if (result.SavedExpenses.Count > 0)
        {
            sb.AppendLine("💸 <b>Expenses Logged</b>");
            foreach (var exp in result.SavedExpenses)
            {
                var merchantPart = string.IsNullOrWhiteSpace(exp.Merchant) ? "" : $" ({Encode(exp.Merchant)})";
                var descPart = string.IsNullOrWhiteSpace(exp.Description) ? "" : $" — {Encode(exp.Description)}";
                sb.AppendLine($"• ₹{exp.Amount:N0} · {Encode(exp.Category)}{merchantPart}{descPart} <code>[{Encode(exp.Bucket)}]</code>");
            }
            sb.AppendLine();
        }

        if (result.SavedHabits.Count > 0)
        {
            sb.AppendLine("✅ <b>Habits Logged</b>");
            foreach (var h in result.SavedHabits)
            {
                sb.AppendLine($"• {Encode(h.Name)}: <b>{h.Value:0.##} {Encode(h.Unit)}</b>");
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(result.ClarificationNeeded))
        {
            sb.AppendLine($"⚠️ <i>Needs review: {Encode(result.ClarificationNeeded)}</i>");
            sb.AppendLine();
        }

        AppendBudgetSection(sb, result.MonthlyBudgetSnapshot);

        await _telegram.SendMessageAsync(chatId, sb.ToString(), replyToMessageId, ct);
    }

    private async Task HandleAnalyticsQuestionAsync(
        string question,
        long chatId,
        long replyToMessageId,
        string? transcriptHeader,
        CancellationToken ct)
    {
        var result = await _analytics.AskAsync(question, chatId, ct);

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(transcriptHeader))
        {
            sb.AppendLine($"🎙️ <i>\"{Encode(transcriptHeader)}\"</i>");
            sb.AppendLine();
        }

        var icon = result.Status == "completed" ? "📊" : "🛡️";
        sb.AppendLine($"{icon} {FormatMarkdownBoldToHtml(result.Answer)}");

        await _telegram.SendMessageAsync(chatId, sb.ToString(), replyToMessageId, ct);
    }

    private async Task<string> BuildLiveBudgetReplyAsync(long chatId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);

        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
            new { ChatId = chatId });

        if (user is null)
            return "No user profile linked to this Telegram chat yet.";

        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        var tz = ResolveTimeZone(user.Timezone);
        var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var monthStartLocal = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var monthStartUtc = new DateTimeOffset(monthStartLocal, tz.GetUtcOffset(monthStartLocal)).ToUniversalTime();

        var totals = await conn.QueryAsync<(string Bucket, decimal Total)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId AND occurred_at >= @MonthStartUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, MonthStartUtc = monthStartUtc });

        var spentByBucket = totals.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        var snapshot = _rules.ComputeMonthlyBudget(profile, spentByBucket);

        var splitLabel = profile is not null
            ? $"{profile.NeedsPct}/{profile.WantsPct}/{profile.InvestPct}"
            : "50/30/20";

        var sb = new StringBuilder();
        sb.AppendLine($"📅 <b>{nowLocal:MMMM yyyy} · {splitLabel} Snapshot</b>");
        sb.AppendLine();
        AppendBudgetSection(sb, snapshot, splitLabel);
        return sb.ToString();
    }

    private static void AppendBudgetSection(
        StringBuilder sb,
        IReadOnlyList<BucketSnapshot> snapshots,
        string? splitLabel = null)
    {
        var resolvedSplit = string.IsNullOrWhiteSpace(splitLabel)
            ? DeriveSplitLabel(snapshots)
            : splitLabel;

        var header = string.IsNullOrWhiteSpace(resolvedSplit)
            ? "📊 <b>This Month's Budget</b>"
            : $"📊 <b>This Month ({resolvedSplit})</b>";

        sb.AppendLine(header);
        foreach (var b in snapshots)
        {
            var statusIcon = b.IsOverBudget ? "🔴" : b.UtilizationPct >= 80m ? "🟡" : "🟢";
            var label = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(b.Bucket);
            sb.AppendLine($"{statusIcon} <b>{label}:</b> ₹{b.SpentThisMonth:N0} / ₹{b.MonthlyBudget:N0} ({b.UtilizationPct:0.#}%) · ₹{b.Remaining:N0} left");
        }
    }

    private static string? DeriveSplitLabel(IReadOnlyList<BucketSnapshot> snapshots)
    {
        var totalBudget = snapshots.Sum(b => b.MonthlyBudget);
        if (totalBudget <= 0m)
            return null;

        var byBucket = snapshots.ToDictionary(b => b.Bucket, b => b.MonthlyBudget, StringComparer.OrdinalIgnoreCase);
        if (byBucket.TryGetValue("needs", out var needs) &&
            byBucket.TryGetValue("wants", out var wants) &&
            byBucket.TryGetValue("invest", out var invest))
        {
            var n = (int)Math.Round(needs / totalBudget * 100m, MidpointRounding.AwayFromZero);
            var w = (int)Math.Round(wants / totalBudget * 100m, MidpointRounding.AwayFromZero);
            var i = (int)Math.Round(invest / totalBudget * 100m, MidpointRounding.AwayFromZero);
            return $"{n}/{w}/{i}";
        }

        return null;
    }

    private static string BuildHelpMessage() =>
        """
        👋 <b>VoiceTrackerBot Ready</b>

        <b>Log expenses &amp; habits</b> (voice note or text):
        • <i>"Spent 350 on Swiggy and walked 4 km today"</i>
        • <i>"Paid 1500 electricity bill and invested 5000 in Nifty SIP"</i>

        <b>Ask analytics questions</b> (voice note or text):
        • <i>"How much did I spend on Swiggy this month?"</i>
        • <code>/ask Break down my spending by bucket</code>

        <b>Commands:</b>
        • <code>/budget</code> — Instant monthly budget status
        • <code>/ask &lt;question&gt;</code> — Query your expenses &amp; habits
        • <code>/help</code> — Show this guide
        """;

    private static bool IsAnalyticsQuestion(string text)
    {
        var trimmed = text.Trim();
        return trimmed.EndsWith('?') || QuestionStarterRegex.IsMatch(trimmed);
    }

    private static string Encode(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string FormatMarkdownBoldToHtml(string text)
    {
        var encoded = Encode(text);
        return MarkdownBoldRegex.Replace(encoded, "<b>$1</b>");
    }

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(tzId); }
        catch { return TimeZoneInfo.Utc; }
    }
}