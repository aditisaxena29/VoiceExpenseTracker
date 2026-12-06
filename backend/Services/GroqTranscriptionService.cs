using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using VoiceTracker.Api.Models;

namespace VoiceTracker.Api.Services;

public interface ITranscriptionService
{
    Task<TranscriptionResult> TranscribeAsync(
        Stream audioStream,
        string fileName,
        string? contentType,
        CancellationToken ct = default);
}

public sealed class GroqTranscriptionService : ITranscriptionService
{
    private const string ModelId = "whisper-large-v3-turbo";
    private const string DomainPrompt =
        "Personal expense and habit log in INR rupees. Common words: Swiggy, Zomato, Blinkit, Zepto, UPI, Amazon, gym, run, water, meditation.";

    private readonly HttpClient _http;
    private readonly ILogger<GroqTranscriptionService> _logger;

    public GroqTranscriptionService(HttpClient http, ILogger<GroqTranscriptionService> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<TranscriptionResult> TranscribeAsync(
        Stream audioStream,
        string fileName,
        string? contentType,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        using var form = new MultipartFormDataContent();
        using var fileContent = new StreamContent(audioStream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        // Groq detects audio format from the filename extension
        form.Add(fileContent, "file", fileName);
        form.Add(new StringContent(ModelId), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("0"), "temperature");
        form.Add(new StringContent(DomainPrompt), "prompt");

        using var response = await _http.PostAsync("audio/transcriptions", form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("Groq Whisper error {StatusCode}: {Body}", (int)response.StatusCode, body);
            throw new HttpRequestException($"Groq transcription failed ({(int)response.StatusCode}): {body}");
        }

        sw.Stop();
        var parsed = JsonSerializer.Deserialize<GroqVerboseResponse>(body)
            ?? throw new InvalidOperationException("Groq returned an empty transcription payload.");

        return new TranscriptionResult(
            Transcript: parsed.Text?.Trim() ?? string.Empty,
            Language: parsed.Language,
            DurationSeconds: parsed.Duration,
            ElapsedMs: sw.ElapsedMilliseconds);
    }

    private sealed class GroqVerboseResponse
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("language")]
        public string? Language { get; set; }

        [JsonPropertyName("duration")]
        public double? Duration { get; set; }
    }
}