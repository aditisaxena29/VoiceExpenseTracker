using System.Collections.Concurrent;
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
    private const int AiPermitLimitPerMinute = 10;

    private static readonly ConcurrentDictionary<long, ChatRateWindow> AiRateLimits = new();

    private static readonly Regex SlashCommandRegex = new(
        @"^/(?<cmd>[a-z]+)(?:@[a-z0-9_]+)?(?:\s+(?<arg>.*))?$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex GreetingRegex = new(
        @"^(hi+|he+y+|hello+|namaste|menu|help|commands|what can you do)[!.\s,?]*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
    private readonly ITelegramLinkingService _linking;
    private readonly IWeeklyReportService _reports;
    private readonly IDbConnectionFactory _db;
    private readonly IFinancialRulesEngine _rules;
    private readonly IConfiguration _config;
    private readonly ILogger<TelegramUpdateHandler> _logger;

    public TelegramUpdateHandler(
        ITelegramBotClient telegram,
        ITranscriptionService transcription,
        IVoiceIngestionService ingestion,
        ITextToSqlService analytics,
        ITelegramLinkingService linking,
        IWeeklyReportService reports,
        IDbConnectionFactory db,
        IFinancialRulesEngine rules,
        IConfiguration config,
        ILogger<TelegramUpdateHandler> logger)
    {
        _telegram = telegram;
        _transcription = transcription;
        _ingestion = ingestion;
        _analytics = analytics;
        _linking = linking;
        _reports = reports;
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

        // Only allow 1-on-1 private chats so group chats cannot mix multiple users' logs
        if (!string.Equals(message.Chat.Type, "private", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Ignored Telegram message from non-private chat {ChatId} (type: {ChatType}).",
                chatId, message.Chat.Type);
            return;
        }

        var firstName = message.From?.FirstName ?? message.Chat.FirstName;
        var username = message.From?.Username ?? message.Chat.Username;
        var text = (message.Text ?? message.Caption)?.Trim();
        var webBaseUrl = ResolveWebBaseUrl();

        try
        {
            // 1. Deterministic text routing BEFORE any user lookup or AI call
            if (!string.IsNullOrWhiteSpace(text))
            {
                var cmdMatch = SlashCommandRegex.Match(text);
                if (cmdMatch.Success)
                {
                    var cmd = cmdMatch.Groups["cmd"].Value.ToLowerInvariant();
                    var arg = cmdMatch.Groups["arg"].Value.Trim();

                    if (cmd == "start" && arg.StartsWith("link_", StringComparison.OrdinalIgnoreCase))
                    {
                        await HandleLinkCommandAsync(arg, chatId, username, firstName, webBaseUrl, message.MessageId, ct);
                        return;
                    }

                    if (cmd == "link")
                    {
                        if (string.IsNullOrWhiteSpace(arg))
                        {
                            await _telegram.SendMessageAsync(
                                chatId,
                                $"Usage: <code>/link YOUR_CODE</code>\nGet a code in <b>Settings → Connect Telegram</b> on {FormatWebLink(webBaseUrl, "LedgerMate Web")}.",
                                message.MessageId,
                                ct);
                            return;
                        }

                        await HandleLinkCommandAsync(arg, chatId, username, firstName, webBaseUrl, message.MessageId, ct);
                        return;
                    }

                    if (cmd == "unlink")
                    {
                        var wasLinked = await _linking.UnlinkByChatIdAsync(chatId, ct);
                        var reply = wasLinked
                            ? $"Disconnected from your LedgerMate account.\n\nReconnect anytime in <b>Settings → Connect Telegram</b> on {FormatWebLink(webBaseUrl, "LedgerMate Web")}."
                            : "This Telegram chat isn't linked to any LedgerMate account right now.";
                        await _telegram.SendMessageAsync(chatId, reply, message.MessageId, ct);
                        return;
                    }

                    if (cmd is "start" or "help" or "commands")
                    {
                        var linkedUserForMenu = await FindLinkedUserAsync(chatId, ct);
                        await _telegram.SendMessageAsync(
                            chatId,
                            BuildWelcomeMenuHtml(linkedUserForMenu is not null, firstName, webBaseUrl),
                            message.MessageId,
                            ct);
                        return;
                    }
                }
                else if (GreetingRegex.IsMatch(text))
                {
                    var linkedUserForMenu = await FindLinkedUserAsync(chatId, ct);
                    await _telegram.SendMessageAsync(
                        chatId,
                        BuildWelcomeMenuHtml(linkedUserForMenu is not null, firstName, webBaseUrl),
                        message.MessageId,
                        ct);
                    return;
                }
            }

            // 2. Resolve linked account (never download audio or call AI for unlinked chats)
            var user = await FindLinkedUserAsync(chatId, ct);
            if (user is null)
            {
                await _telegram.SendMessageAsync(
                    chatId,
                    BuildWelcomeMenuHtml(isLinked: false, firstName, webBaseUrl),
                    message.MessageId,
                    ct);
                return;
            }

            // 3. Linked-only commands
            if (!string.IsNullOrWhiteSpace(text))
            {
                var cmdMatch = SlashCommandRegex.Match(text);
                if (cmdMatch.Success)
                {
                    var cmd = cmdMatch.Groups["cmd"].Value.ToLowerInvariant();
                    var arg = cmdMatch.Groups["arg"].Value.Trim();

                    if (cmd == "today")
                    {
                        await _telegram.SendTypingAsync(chatId, ct);
                        var reply = await BuildTodayReplyAsync(user, ct);
                        await _telegram.SendMessageAsync(chatId, reply, message.MessageId, ct);
                        return;
                    }

                    if (cmd == "month")
                    {
                        await _telegram.SendTypingAsync(chatId, ct);
                        var reply = await BuildMonthReplyAsync(user, ct);
                        await _telegram.SendMessageAsync(chatId, reply, message.MessageId, ct);
                        return;
                    }

                    if (cmd == "budget")
                    {
                        await _telegram.SendTypingAsync(chatId, ct);
                        var reply = await BuildLiveBudgetReplyAsync(user, ct);
                        await _telegram.SendMessageAsync(chatId, reply, message.MessageId, ct);
                        return;
                    }

                    if (cmd == "report")
                    {
                        if (!TryConsumeAiQuota(chatId))
                        {
                            await SendRateLimitReplyAsync(chatId, message.MessageId, ct);
                            return;
                        }

                        await _telegram.SendTypingAsync(chatId, ct);
                        var report = await _reports.GenerateAndSendForUserAsync(user.Id, sendNotifications: true, ct);
                        if (!report.TelegramSent)
                        {
                            await _telegram.SendMessageAsync(
                                chatId,
                                "⚠️ Your weekly report was generated and saved, but sending it to Telegram failed. Please try again in a moment.",
                                message.MessageId,
                                ct);
                        }
                        return;
                    }

                    if (cmd == "ask")
                    {
                        if (string.IsNullOrWhiteSpace(arg))
                        {
                            await _telegram.SendMessageAsync(
                                chatId,
                                "Usage: <code>/ask How much did I spend on food this month?</code>",
                                message.MessageId,
                                ct);
                            return;
                        }

                        if (!TryConsumeAiQuota(chatId))
                        {
                            await SendRateLimitReplyAsync(chatId, message.MessageId, ct);
                            return;
                        }

                        await _telegram.SendTypingAsync(chatId, ct);
                        await HandleAnalyticsQuestionAsync(user, arg, chatId, message.MessageId, transcriptHeader: null, ct);
                        return;
                    }

                    await _telegram.SendMessageAsync(
                        chatId,
                        $"Unknown command <code>/{Encode(cmd)}</code>. Send <code>/help</code> to see available commands.",
                        message.MessageId,
                        ct);
                    return;
                }
            }

            // 4. AI-powered voice/audio or natural text flows (rate-limited per chat)
            if (message.Voice is null && message.Audio is null && string.IsNullOrWhiteSpace(text))
            {
                await _telegram.SendMessageAsync(
                    chatId,
                    BuildWelcomeMenuHtml(isLinked: true, firstName, webBaseUrl),
                    message.MessageId,
                    ct);
                return;
            }

            if (!TryConsumeAiQuota(chatId))
            {
                await SendRateLimitReplyAsync(chatId, message.MessageId, ct);
                return;
            }

            await _telegram.SendTypingAsync(chatId, ct);

            if (message.Voice is not null || message.Audio is not null)
            {
                await HandleAudioMessageAsync(user, message, chatId, ct);
                return;
            }

            if (IsAnalyticsQuestion(text!))
            {
                await HandleAnalyticsQuestionAsync(user, text!, chatId, message.MessageId, transcriptHeader: null, ct);
            }
            else
            {
                await HandleIngestionAsync(
                    user: user,
                    transcript: text!,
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

    private async Task HandleLinkCommandAsync(
        string rawToken,
        long chatId,
        string? username,
        string? firstName,
        string webBaseUrl,
        long replyToMessageId,
        CancellationToken ct)
    {
        var result = await _linking.TryLinkAsync(rawToken, chatId, username, ct);

        switch (result.Outcome)
        {
            case LinkTelegramOutcome.Linked:
                var accountLabel = string.IsNullOrWhiteSpace(result.DisplayName)
                    ? "your LedgerMate account"
                    : $"<b>{Encode(result.DisplayName)}</b>";
                await _telegram.SendMessageAsync(
                    chatId,
                    $"✅ Linked to {accountLabel}!\n\n{BuildWelcomeMenuHtml(isLinked: true, firstName, webBaseUrl)}",
                    replyToMessageId,
                    ct);
                break;

            case LinkTelegramOutcome.AlreadyLinkedToSameAccount:
                await _telegram.SendMessageAsync(
                    chatId,
                    "✅ This Telegram chat is already linked to your LedgerMate account.\nSend <code>/help</code> anytime to see commands.",
                    replyToMessageId,
                    ct);
                break;

            case LinkTelegramOutcome.ChatAlreadyLinkedToAnotherAccount:
                await _telegram.SendMessageAsync(
                    chatId,
                    "⚠️ This Telegram chat is already linked to a different LedgerMate account. Send <code>/unlink</code> here first if you want to switch accounts.",
                    replyToMessageId,
                    ct);
                break;

            default:
                await _telegram.SendMessageAsync(
                    chatId,
                    $"⚠️ That link code is invalid or expired (codes expire after 10 minutes).\nGenerate a fresh code in <b>Settings → Connect Telegram</b> on {FormatWebLink(webBaseUrl, "LedgerMate Web")}.",
                    replyToMessageId,
                    ct);
                break;
        }
    }

    private async Task HandleAudioMessageAsync(
        UserRecord user,
        TelegramMessage message,
        long chatId,
        CancellationToken ct)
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
                user,
                transcription.Transcript,
                chatId,
                message.MessageId,
                transcriptHeader: transcription.Transcript,
                ct);
        }
        else
        {
            await HandleIngestionAsync(
                user: user,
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
        UserRecord user,
        string transcript,
        string messageType,
        string externalMessageId,
        long chatId,
        long replyToMessageId,
        bool includeTranscriptHeader,
        CancellationToken ct)
    {
        var result = await _ingestion.IngestForUserAsync(
            userId: user.Id,
            transcript: transcript,
            channel: "telegram",
            messageType: messageType,
            externalMessageId: externalMessageId,
            ct: ct);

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
            if (!string.IsNullOrWhiteSpace(result.ClarificationNeeded))
            {
                sb.AppendLine($"❓ {Encode(result.ClarificationNeeded)}");
            }
            else
            {
                sb.AppendLine("No expenses or habits were detected in that message.");
                sb.AppendLine("\nTip: Send <code>/help</code> to see examples, or prefix questions with <code>/ask</code>.");
            }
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
                sb.AppendLine($"• {FormatMoney(exp.Amount, exp.Currency)} · {Encode(exp.Category)}{merchantPart}{descPart} <code>[{Encode(exp.Bucket)}]</code>");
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

        AppendBudgetSection(sb, result.MonthlyBudgetSnapshot, user.Currency);
        await _telegram.SendMessageAsync(chatId, sb.ToString(), replyToMessageId, ct);
    }

    private async Task HandleAnalyticsQuestionAsync(
        UserRecord user,
        string question,
        long chatId,
        long replyToMessageId,
        string? transcriptHeader,
        CancellationToken ct)
    {
        var result = await _analytics.AskForUserAsync(user.Id, question, ct);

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

    private async Task<string> BuildTodayReplyAsync(UserRecord user, CancellationToken ct)
    {
        var tz = ResolveTimeZone(user.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var todayLocal = DateOnly.FromDateTime(localNow.DateTime);
        var dayStartLocal = todayLocal.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var dayEndLocal = todayLocal.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var startUtc = new DateTimeOffset(dayStartLocal, tz.GetUtcOffset(dayStartLocal)).ToUniversalTime();
        var endUtc = new DateTimeOffset(dayEndLocal, tz.GetUtcOffset(dayEndLocal)).ToUniversalTime();

        await using var conn = await _db.OpenAppConnectionAsync(ct);

        var summary = await conn.QuerySingleAsync<(int Count, decimal Total)>(
            """
            SELECT COUNT(*)::int AS count, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc;
            """,
            new { UserId = user.Id, StartUtc = startUtc, EndUtc = endUtc });

        var expenses = (await conn.QueryAsync<(decimal Amount, string Category, string? Merchant, string Bucket)>(
            """
            SELECT amount, category, merchant, bucket
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            ORDER BY occurred_at DESC
            LIMIT 10;
            """,
            new { UserId = user.Id, StartUtc = startUtc, EndUtc = endUtc })).ToList();

        var habits = (await conn.QueryAsync<(string Name, string Unit, decimal Total)>(
            """
            SELECT h.name, h.unit, SUM(hl.value) AS total
            FROM public.habit_logs hl
            INNER JOIN public.habits h ON h.id = hl.habit_id
            WHERE hl.user_id = @UserId
              AND h.user_id = @UserId
              AND hl.logged_date = CAST(@Today AS date)
            GROUP BY h.name, h.unit
            ORDER BY h.name ASC;
            """,
            new { UserId = user.Id, Today = todayLocal.ToDateTime(TimeOnly.MinValue) })).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"📅 <b>Today ({localNow:ddd, dd MMM yyyy})</b>");
        sb.AppendLine();

        sb.AppendLine($"💸 <b>Expenses:</b> {FormatMoney(summary.Total, user.Currency)} ({summary.Count})");
        if (expenses.Count == 0)
        {
            sb.AppendLine("• No expenses logged yet today.");
        }
        else
        {
            foreach (var e in expenses)
            {
                var merchant = string.IsNullOrWhiteSpace(e.Merchant) ? "" : $" ({Encode(e.Merchant)})";
                sb.AppendLine($"• {FormatMoney(e.Amount, user.Currency)} · {Encode(e.Category)}{merchant} <code>[{Encode(e.Bucket)}]</code>");
            }
            if (summary.Count > expenses.Count)
                sb.AppendLine($"<i>…and {summary.Count - expenses.Count} more</i>");
        }

        sb.AppendLine();
        sb.AppendLine("✅ <b>Habits Logged Today</b>");
        if (habits.Count == 0)
        {
            sb.AppendLine("• No habits logged yet today.");
        }
        else
        {
            foreach (var h in habits)
            {
                sb.AppendLine($"• {Encode(h.Name)}: <b>{h.Total:0.##} {Encode(h.Unit)}</b>");
            }
        }

        return sb.ToString();
    }

    private async Task<string> BuildMonthReplyAsync(UserRecord user, CancellationToken ct)
    {
        var tz = ResolveTimeZone(user.Timezone);
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var monthStartLocal = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var monthEndLocal = monthStartLocal.AddMonths(1);
        var startUtc = new DateTimeOffset(monthStartLocal, tz.GetUtcOffset(monthStartLocal)).ToUniversalTime();
        var endUtc = new DateTimeOffset(monthEndLocal, tz.GetUtcOffset(monthEndLocal)).ToUniversalTime();

        await using var conn = await _db.OpenAppConnectionAsync(ct);

        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        var bucketTotals = (await conn.QueryAsync<(string Bucket, decimal Total, int Count)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total, COUNT(*)::int AS count
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, StartUtc = startUtc, EndUtc = endUtc })).ToList();

        var topCategories = (await conn.QueryAsync<(string Category, decimal Total)>(
            """
            SELECT category, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @StartUtc
              AND occurred_at < @EndUtc
            GROUP BY category
            ORDER BY total DESC
            LIMIT 3;
            """,
            new { UserId = user.Id, StartUtc = startUtc, EndUtc = endUtc })).ToList();

        var spentByBucket = bucketTotals.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        var snapshot = _rules.ComputeMonthlyBudget(profile, spentByBucket);
        var totalSpent = bucketTotals.Sum(x => x.Total);
        var txCount = bucketTotals.Sum(x => x.Count);
        var splitLabel = profile is not null
            ? $"{profile.NeedsPct}/{profile.WantsPct}/{profile.InvestPct}"
            : "50/30/20";

        var sb = new StringBuilder();
        sb.AppendLine($"🗓️ <b>{localNow:MMMM yyyy} Summary</b>");
        sb.AppendLine($"Total spent: <b>{FormatMoney(totalSpent, user.Currency)}</b> across {txCount} transactions");
        sb.AppendLine();

        AppendBudgetSection(sb, snapshot, user.Currency, splitLabel);

        if (topCategories.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("🏷️ <b>Top Categories</b>");
            foreach (var c in topCategories)
            {
                sb.AppendLine($"• {Encode(c.Category)}: {FormatMoney(c.Total, user.Currency)}");
            }
        }

        return sb.ToString();
    }

    private async Task<string> BuildLiveBudgetReplyAsync(UserRecord user, CancellationToken ct)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);

        var profile = await conn.QuerySingleOrDefaultAsync<BudgetProfileRecord>(
            "SELECT * FROM public.budget_profiles WHERE user_id = @UserId;",
            new { UserId = user.Id });

        var tz = ResolveTimeZone(user.Timezone);
        var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
        var monthStartLocal = new DateTime(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var monthEndLocal = monthStartLocal.AddMonths(1);
        var monthStartUtc = new DateTimeOffset(monthStartLocal, tz.GetUtcOffset(monthStartLocal)).ToUniversalTime();
        var monthEndUtc = new DateTimeOffset(monthEndLocal, tz.GetUtcOffset(monthEndLocal)).ToUniversalTime();

        var totals = await conn.QueryAsync<(string Bucket, decimal Total)>(
            """
            SELECT bucket, COALESCE(SUM(amount), 0) AS total
            FROM public.expenses
            WHERE user_id = @UserId
              AND occurred_at >= @MonthStartUtc
              AND occurred_at < @MonthEndUtc
            GROUP BY bucket;
            """,
            new { UserId = user.Id, MonthStartUtc = monthStartUtc, MonthEndUtc = monthEndUtc });

        var spentByBucket = totals.ToDictionary(x => x.Bucket, x => x.Total, StringComparer.OrdinalIgnoreCase);
        var snapshot = _rules.ComputeMonthlyBudget(profile, spentByBucket);

        var splitLabel = profile is not null
            ? $"{profile.NeedsPct}/{profile.WantsPct}/{profile.InvestPct}"
            : "50/30/20";

        var sb = new StringBuilder();
        sb.AppendLine($"📅 <b>{nowLocal:MMMM yyyy} · {splitLabel} Snapshot</b>");
        sb.AppendLine();
        AppendBudgetSection(sb, snapshot, user.Currency, splitLabel);
        return sb.ToString();
    }

    private async Task<UserRecord?> FindLinkedUserAsync(long chatId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT * FROM public.users WHERE telegram_chat_id = @ChatId;",
            new { ChatId = chatId });
    }

    private static string BuildWelcomeMenuHtml(bool isLinked, string? firstName, string webBaseUrl)
    {
        var name = string.IsNullOrWhiteSpace(firstName) ? "there" : Encode(firstName.Trim());

        if (!isLinked)
        {
            return $"""
                👋 <b>Hi {name}! Welcome to LedgerMate</b> (Finance &amp; Habits AI)

                Track expenses, log habits, and query your spending using simple voice notes or text.

                <b>What you can do once linked:</b>
                • <b>Log expenses:</b> <i>"Spent 250 on lunch via UPI"</i>
                • <b>Log habits:</b> <i>"Walked 4 km today"</i>
                • <b>Ask AI analytics:</b> <i>"How much did I spend on Swiggy this month?"</i>
                • <b>Weekly digest:</b> Automatic Sunday 8 PM summary in Telegram

                <b>Get started (~30 seconds):</b>
                1. Sign in on {FormatWebLink(webBaseUrl, "LedgerMate Web")}
                2. Open <b>Settings → Connect Telegram</b>
                3. Tap the link button (or send <code>/link YOUR_CODE</code>)

                Send <code>/help</code> anytime to view this message again.
                """;
        }

        return $"""
            👋 <b>Hi {name}! LedgerMate is ready</b>

            Send a <b>voice note</b> or a <b>plain message</b>—no strict format needed.

            <b>Log Expenses &amp; Habits</b>
            • <i>"Spent 350 on Swiggy and walked 4 km today"</i>
            • <i>"Paid 1500 electricity bill and invested 5000 in Nifty SIP"</i>

            <b>Ask Your AI Analyst</b>
            • <i>"How much did I spend on Swiggy this month?"</i>
            • <code>/ask Break down my spending by bucket</code>

            <b>Commands</b>
            • <code>/today</code> — Today's expenses &amp; habits
            • <code>/month</code> — Current month summary &amp; top categories
            • <code>/budget</code> — Live monthly budget status
            • <code>/ask &lt;question&gt;</code> — Query your expenses &amp; habits
            • <code>/report</code> — Generate &amp; send your 7-day weekly digest
            • <code>/help</code> — Show this guide
            • <code>/unlink</code> — Disconnect Telegram from your web account

            <b>Dashboard:</b> {FormatWebLink(webBaseUrl, "Open LedgerMate Web")}
            """;
    }

    private static string FormatWebLink(string webBaseUrl, string label)
    {
        var encodedUrl = Encode(webBaseUrl);
        var encodedLabel = Encode(label);

        return webBaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? $"<a href=\"{encodedUrl}\">{encodedLabel}</a>"
            : $"{encodedLabel} (<code>{encodedUrl}</code>)";
    }

    private static void AppendBudgetSection(
        StringBuilder sb,
        IReadOnlyList<BucketSnapshot> snapshots,
        string currency,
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
            sb.AppendLine($"{statusIcon} <b>{label}:</b> {FormatMoney(b.SpentThisMonth, currency)} / {FormatMoney(b.MonthlyBudget, currency)} ({b.UtilizationPct:0.#}%) · {FormatMoney(b.Remaining, currency)} left");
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

    private async Task SendRateLimitReplyAsync(long chatId, long replyToMessageId, CancellationToken ct) =>
        await _telegram.SendMessageAsync(
            chatId,
            "⏳ Rate limit reached (max 10 AI messages/minute). Please wait a moment and try again. Non-AI commands like <code>/today</code>, <code>/month</code>, <code>/budget</code>, and <code>/help</code> still work immediately.",
            replyToMessageId,
            ct);

    private static bool TryConsumeAiQuota(long chatId)
    {
        var now = DateTimeOffset.UtcNow;

        if (AiRateLimits.Count > 500)
        {
            foreach (var entry in AiRateLimits)
            {
                if (now - entry.Value.WindowStart > TimeSpan.FromMinutes(2))
                    AiRateLimits.TryRemove(entry.Key, out _);
            }
        }

        var bucket = AiRateLimits.GetOrAdd(chatId, _ => new ChatRateWindow(now));
        lock (bucket)
        {
            if (now - bucket.WindowStart >= TimeSpan.FromMinutes(1))
            {
                bucket.WindowStart = now;
                bucket.Count = 1;
                return true;
            }

            if (bucket.Count >= AiPermitLimitPerMinute)
                return false;

            bucket.Count++;
            return true;
        }
    }

    private string ResolveWebBaseUrl()
    {
        var configured = _config["App:WebBaseUrl"]?.Trim().TrimEnd('/');
        return string.IsNullOrWhiteSpace(configured) ? "http://localhost:5173" : configured;
    }

    private static bool IsAnalyticsQuestion(string text)
    {
        var trimmed = text.Trim();
        return trimmed.EndsWith('?') || QuestionStarterRegex.IsMatch(trimmed);
    }

    private static string FormatMoney(decimal amount, string? currency)
    {
        var code = string.IsNullOrWhiteSpace(currency) ? "INR" : currency.Trim().ToUpperInvariant();
        var formatted = amount % 1m == 0m ? $"{amount:N0}" : $"{amount:N2}";
        return code == "INR" ? $"₹{formatted}" : $"{Encode(code)} {formatted}";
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

    private sealed class ChatRateWindow(DateTimeOffset windowStart)
    {
        public DateTimeOffset WindowStart { get; set; } = windowStart;
        public int Count { get; set; }
    }
}