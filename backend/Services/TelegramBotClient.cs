using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public sealed record TelegramSendResult(
    bool Success,
    bool IsBlockedByUser,
    int StatusCode,
    string? ErrorDetail = null);

public interface ITelegramBotClient
{
    Task SendTypingAsync(long chatId, CancellationToken ct = default);
    Task SendMessageAsync(long chatId, string htmlText, long? replyToMessageId = null, CancellationToken ct = default);
    Task<TelegramSendResult> SendMessageDetailedAsync(long chatId, string htmlText, long? replyToMessageId = null, CancellationToken ct = default);
    Task<DownloadedTelegramFile> DownloadFileAsync(string fileId, string? fallbackFileName = null, string? fallbackContentType = null, CancellationToken ct = default);
}

public sealed class TelegramBotClient : ITelegramBotClient
{
    private const int MaxTelegramChunkLength = 3900;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly Regex AnchorTagRegex = new(
        @"<a\s+href=""([^""]+)""[^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(
        "<[^>]+>",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _botToken;
    private readonly ILogger<TelegramBotClient> _logger;

    public TelegramBotClient(
        HttpClient http,
        IConfiguration config,
        ILogger<TelegramBotClient> logger)
    {
        _http = http;
        _botToken = config["Telegram:BotToken"]
            ?? throw new InvalidOperationException("Telegram:BotToken is missing in configuration.");
        _logger = logger;
    }

    public async Task SendTypingAsync(long chatId, CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { chat_id = chatId, action = "typing" });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var _ = await _http.PostAsync(BuildBotUri("sendChatAction"), content, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Non-fatal error sending Telegram typing indicator.");
        }
    }

    public async Task SendMessageAsync(
        long chatId,
        string htmlText,
        long? replyToMessageId = null,
        CancellationToken ct = default)
    {
        _ = await SendMessageDetailedAsync(chatId, htmlText, replyToMessageId, ct);
    }

    public async Task<TelegramSendResult> SendMessageDetailedAsync(
        long chatId,
        string htmlText,
        long? replyToMessageId = null,
        CancellationToken ct = default)
    {
        var chunks = SplitMessage(htmlText, MaxTelegramChunkLength);
        TelegramSendResult lastResult = new(true, false, 200);

        for (var i = 0; i < chunks.Count; i++)
        {
            var replyId = i == 0 ? replyToMessageId : null;
            lastResult = await SendSingleChunkAsync(chatId, chunks[i], replyId, ct);
            if (!lastResult.Success)
                return lastResult;

            if (i + 1 < chunks.Count)
                await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        return lastResult;
    }

    private async Task<TelegramSendResult> SendSingleChunkAsync(
        long chatId,
        string chunkHtml,
        long? replyToMessageId,
        CancellationToken ct)
    {
        var replyParams = replyToMessageId is not null
            ? new { message_id = replyToMessageId.Value, allow_sending_without_reply = true }
            : null;

        var payload = new
        {
            chat_id = chatId,
            text = chunkHtml,
            parse_mode = "HTML",
            reply_parameters = replyParams
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(BuildBotUri("sendMessage"), content, ct);

        if (response.IsSuccessStatusCode)
            return new TelegramSendResult(true, false, (int)response.StatusCode);

        var statusCode = (int)response.StatusCode;
        var errBody = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("Telegram sendMessage blocked ({StatusCode}) for chat {ChatId}: {Body}",
                statusCode, chatId, errBody);
            return new TelegramSendResult(false, true, statusCode, errBody);
        }

        // Only retry as plain text on 400 (HTML parse / entity errors), not 429 or 5xx
        if (response.StatusCode != HttpStatusCode.BadRequest)
        {
            _logger.LogError("Telegram sendMessage failed ({StatusCode}) for chat {ChatId}: {Body}",
                statusCode, chatId, errBody);
            return new TelegramSendResult(false, false, statusCode, errBody);
        }

        _logger.LogWarning("Telegram HTML sendMessage failed ({StatusCode}): {Body}. Retrying as plain text.",
            statusCode, errBody);

        var fallbackJson = JsonSerializer.Serialize(new
        {
            chat_id = chatId,
            text = ToPlainText(chunkHtml),
            reply_parameters = replyParams
        }, JsonOptions);

        using var fallbackContent = new StringContent(fallbackJson, Encoding.UTF8, "application/json");
        using var fallbackRes = await _http.PostAsync(BuildBotUri("sendMessage"), fallbackContent, ct);
        if (fallbackRes.IsSuccessStatusCode)
            return new TelegramSendResult(true, false, (int)fallbackRes.StatusCode);

        var fallbackStatus = (int)fallbackRes.StatusCode;
        var fallbackErr = await fallbackRes.Content.ReadAsStringAsync(ct);
        var isBlocked = fallbackRes.StatusCode == HttpStatusCode.Forbidden;

        _logger.LogError("Telegram plain-text sendMessage failed ({StatusCode}): {Body}",
            fallbackStatus, fallbackErr);
        return new TelegramSendResult(false, isBlocked, fallbackStatus, fallbackErr);
    }

    public async Task<DownloadedTelegramFile> DownloadFileAsync(
        string fileId,
        string? fallbackFileName = null,
        string? fallbackContentType = null,
        CancellationToken ct = default)
    {
        using var metaResponse = await _http.GetAsync(
            BuildBotUri($"getFile?file_id={Uri.EscapeDataString(fileId)}"), ct);
        var metaBody = await metaResponse.Content.ReadAsStringAsync(ct);

        if (!metaResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"Telegram getFile failed ({(int)metaResponse.StatusCode}): {metaBody}");

        using var doc = JsonDocument.Parse(metaBody);
        var filePath = doc.RootElement.GetProperty("result").GetProperty("file_path").GetString()
            ?? throw new InvalidOperationException("Telegram getFile response did not include file_path.");

        using var fileResponse = await _http.GetAsync(BuildFileUri(filePath), ct);
        if (!fileResponse.IsSuccessStatusCode)
            throw new HttpRequestException($"Telegram file download failed ({(int)fileResponse.StatusCode}).");

        var memoryStream = new MemoryStream();
        await fileResponse.Content.CopyToAsync(memoryStream, ct);
        memoryStream.Position = 0;

        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(fileName) || !Path.HasExtension(fileName))
        {
            fileName = string.IsNullOrWhiteSpace(fallbackFileName) ? "voice.ogg" : fallbackFileName;
        }

        // Telegram voice notes arrive as .oga (Opus in Ogg); Groq recognizes .ogg reliably
        if (fileName.EndsWith(".oga", StringComparison.OrdinalIgnoreCase))
        {
            fileName = Path.ChangeExtension(fileName, ".ogg");
        }

        var contentType = string.IsNullOrWhiteSpace(fallbackContentType)
            ? "audio/ogg"
            : fallbackContentType;

        return new DownloadedTelegramFile(memoryStream, fileName, contentType);
    }

    private static List<string> SplitMessage(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return [text];

        var chunks = new List<string>();
        var remaining = text;

        while (remaining.Length > maxLength)
        {
            var window = remaining[..maxLength];
            var splitAt = window.LastIndexOf("\n\n", StringComparison.Ordinal);
            if (splitAt < maxLength / 3)
                splitAt = window.LastIndexOf('\n');
            if (splitAt < maxLength / 3)
                splitAt = maxLength;

            var chunk = remaining[..splitAt].TrimEnd();
            if (chunk.Length > 0)
                chunks.Add(chunk);

            remaining = remaining[splitAt..].TrimStart('\r', '\n');
        }

        var tail = remaining.TrimEnd();
        if (tail.Length > 0)
            chunks.Add(tail);

        return chunks;
    }

    private static string ToPlainText(string html)
    {
        var withLinks = AnchorTagRegex.Replace(html, "$2 ($1)");
        var noTags = HtmlTagRegex.Replace(withLinks, string.Empty);
        return WebUtility.HtmlDecode(noTags);
    }

    private Uri BuildBotUri(string methodAndQuery) =>
        new($"https://api.telegram.org/bot{_botToken}/{methodAndQuery}");

    private Uri BuildFileUri(string filePath) =>
        new($"https://api.telegram.org/file/bot{_botToken}/{filePath.TrimStart('/')}");
}