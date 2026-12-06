using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class VoiceController : ControllerBase
{
    private const long MaxFileBytes = 25 * 1024 * 1024; // 25 MB Groq free-tier limit
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".mp3", ".wav", ".m4a", ".webm", ".mp4", ".flac", ".mpeg", ".mpga"
    };

    private readonly ITranscriptionService _transcription;

    public VoiceController(ITranscriptionService transcription) => _transcription = transcription;

    [HttpPost("transcribe")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxFileBytes)]
    public async Task<IActionResult> Transcribe(IFormFile? audio, CancellationToken ct)
    {
        if (audio is null || audio.Length == 0)
            return BadRequest(new { error = "Upload a non-empty audio file in the 'audio' form field." });

        if (audio.Length > MaxFileBytes)
            return BadRequest(new { error = "Audio exceeds the 25 MB limit." });

        var ext = Path.GetExtension(audio.FileName);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensions.Contains(ext))
            return BadRequest(new { error = $"Unsupported audio format '{ext}'." });

        await using var stream = audio.OpenReadStream();
        var result = await _transcription.TranscribeAsync(stream, audio.FileName, audio.ContentType, ct);
        return Ok(result);
    }
}