using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AnalyticsController : ControllerBase
{
    private const long MaxFileBytes = 25 * 1024 * 1024;
    private readonly ITextToSqlService _analytics;
    private readonly ITranscriptionService _transcription;

    public AnalyticsController(ITextToSqlService analytics, ITranscriptionService transcription)
    {
        _analytics = analytics;
        _transcription = transcription;
    }

    [HttpPost("query")]
    public async Task<IActionResult> Query([FromBody] AnalyticsQueryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
            return BadRequest(new { error = "Question cannot be empty." });

        var result = await _analytics.AskAsync(request.Question.Trim(), ct: ct);
        return Ok(result);
    }

    [HttpPost("query-audio")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> QueryAudio(IFormFile? audio, CancellationToken ct)
    {
        if (audio is null || audio.Length == 0)
            return BadRequest(new { error = "Upload a non-empty audio file in the 'audio' form field." });

        await using var stream = audio.OpenReadStream();
        var contentType = NormalizeContentType(audio.ContentType);
        var transcribed = await _transcription.TranscribeAsync(stream, audio.FileName, contentType, ct);

        if (string.IsNullOrWhiteSpace(transcribed.Transcript))
            return UnprocessableEntity(new { error = "Audio produced an empty transcript." });

        var result = await _analytics.AskAsync(transcribed.Transcript, ct: ct);
        return Ok(result);
    }

    private static string NormalizeContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return "audio/webm";

        var baseType = contentType.Split(';')[0].Trim();
        return string.IsNullOrWhiteSpace(baseType) ? "audio/webm" : baseType;
    }
}