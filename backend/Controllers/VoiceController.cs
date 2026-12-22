using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VoiceTracker.Api.Auth;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting("ai-per-user")]
public sealed class VoiceController : ControllerBase
{
    private const long MaxFileBytes = 25 * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".mp3", ".wav", ".m4a", ".webm", ".mp4", ".flac", ".mpeg", ".mpga"
    };

    private readonly ITranscriptionService _transcription;
    private readonly IVoiceIngestionService _ingestion;
    private readonly ICurrentUser _currentUser;

    public VoiceController(
        ITranscriptionService transcription,
        IVoiceIngestionService ingestion,
        ICurrentUser currentUser)
    {
        _transcription = transcription;
        _ingestion = ingestion;
        _currentUser = currentUser;
    }

    [HttpPost("transcribe")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> Transcribe(IFormFile? audio, CancellationToken ct)
    {
        var validationError = ValidateAudio(audio);
        if (validationError is not null)
            return BadRequest(new { error = validationError });

        await using var stream = audio!.OpenReadStream();
        var contentType = NormalizeContentType(audio.ContentType);
        var result = await _transcription.TranscribeAsync(stream, audio.FileName, contentType, ct);
        return Ok(result);
    }

    [HttpPost("ingest-text")]
    public async Task<IActionResult> IngestText([FromBody] IngestTextRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
            return BadRequest(new { error = "Text cannot be empty." });

        var externalId = string.IsNullOrWhiteSpace(request.ExternalMessageId)
            ? $"web-{Guid.NewGuid():N}"
            : request.ExternalMessageId.Trim();

        var result = await _ingestion.IngestForUserAsync(
            userId: _currentUser.UserId,
            transcript: request.Text.Trim(),
            channel: "web_pwa",
            messageType: "text",
            externalMessageId: externalId,
            ct: ct);

        return Ok(result);
    }

    [HttpPost("ingest-audio")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> IngestAudio(
        IFormFile? audio,
        [FromForm] string? externalMessageId,
        CancellationToken ct)
    {
        var validationError = ValidateAudio(audio);
        if (validationError is not null)
            return BadRequest(new { error = validationError });

        await using var stream = audio!.OpenReadStream();
        var contentType = NormalizeContentType(audio.ContentType);
        var transcription = await _transcription.TranscribeAsync(stream, audio.FileName, contentType, ct);

        if (string.IsNullOrWhiteSpace(transcription.Transcript))
            return UnprocessableEntity(new { error = "Audio produced an empty transcript." });

        var extId = string.IsNullOrWhiteSpace(externalMessageId)
            ? $"web-audio-{Guid.NewGuid():N}"
            : externalMessageId.Trim();

        var result = await _ingestion.IngestForUserAsync(
            userId: _currentUser.UserId,
            transcript: transcription.Transcript,
            channel: "web_pwa",
            messageType: "voice",
            externalMessageId: extId,
            ct: ct);

        return Ok(result);
    }

    private static string? ValidateAudio(IFormFile? audio)
    {
        if (audio is null || audio.Length == 0)
            return "Upload a non-empty audio file in the 'audio' form field.";

        if (audio.Length > MaxFileBytes)
            return "Audio exceeds the 25 MB limit.";

        var ext = Path.GetExtension(audio.FileName);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensions.Contains(ext))
            return $"Unsupported audio format '{ext}'.";

        return null;
    }

    private static string NormalizeContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return "audio/webm";

        var baseType = contentType.Split(';')[0].Trim();
        return string.IsNullOrWhiteSpace(baseType) ? "audio/webm" : baseType;
    }
}