using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface ITelegramBotClient
{
    Task SendTypingAsync(long chatId, CancellationToken ct = default);
    Task SendMessageAsync(long chatId, string htmlText, long? replyToMessageId = null, CancellationToken ct = default);
    Task<DownloadedTelegramFile> DownloadFileAsync(string fileId, string? fallbackFileName = null, string? fallbackContentType = null, CancellationToken ct = default);
}

public sealed class TelegramBotClient : ITelegramBotClient
{
    private const int MaxTelegramMessageLength = 4000;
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
        var safeText = htmlText.Length > MaxTelegramMessageLength
            ? htmlText[..MaxTelegramMessageLength] + "\n…"
            : htmlText;

        var payload = new
        {
            chat_id = chatId,
            text = safeText,
            parse_mode = "HTML",
            reply_parameters = replyToMessageId is not null
                ? new { message_id = replyToMessageId.Value }
                : null
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(BuildBotUri("sendMessage"), content, ct);

        if (response.IsSuccessStatusCode)
            return;

        var errBody = await response.Content.ReadAsStringAsync(ct);
        _logger.LogWarning("Telegram HTML sendMessage failed ({StatusCode}): {Body}. Retrying as plain text.",
            (int)response.StatusCode, errBody);

        // Fallback without parse_mode so the user still gets a reply
        var fallbackJson = JsonSerializer.Serialize(new { chat_id = chatId, text = safeText });
        using var fallbackContent = new StringContent(fallbackJson, Encoding.UTF8, "application/json");
        using var fallbackRes = await _http.PostAsync(BuildBotUri("sendMessage"), fallbackContent, ct);
        if (!fallbackRes.IsSuccessStatusCode)
        {
            var fallbackErr = await fallbackRes.Content.ReadAsStringAsync(ct);
            _logger.LogError("Telegram plain-text sendMessage failed ({StatusCode}): {Body}",
                (int)fallbackRes.StatusCode, fallbackErr);
        }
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

    private Uri BuildBotUri(string methodAndQuery) =>
        new($"https://api.telegram.org/bot{_botToken}/{methodAndQuery}");

    private Uri BuildFileUri(string filePath) =>
        new($"https://api.telegram.org/file/bot{_botToken}/{filePath.TrimStart('/')}");
}