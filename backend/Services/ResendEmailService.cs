using System.Text;
using System.Text.Json;

namespace VoiceTracker.Api.Services;

public interface IEmailService
{
    Task<(bool Sent, string? Error)> SendHtmlAsync(
        string toEmail,
        string subject,
        string htmlBody,
        CancellationToken ct = default);
}

public sealed class ResendEmailService : IEmailService
{
    private readonly HttpClient _http;
    private readonly string _fromEmail;
    private readonly ILogger<ResendEmailService> _logger;

    public ResendEmailService(
        HttpClient http,
        IConfiguration config,
        ILogger<ResendEmailService> logger)
    {
        _http = http;
        _fromEmail = config["Resend:FromEmail"] ?? "VoiceTracker <onboarding@resend.dev>";
        _logger = logger;
    }

    public async Task<(bool Sent, string? Error)> SendHtmlAsync(
        string toEmail,
        string subject,
        string htmlBody,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
            return (false, "Recipient email address is empty.");

        var payload = JsonSerializer.Serialize(new
        {
            from = _fromEmail,
            to = new[] { toEmail.Trim() },
            subject,
            html = htmlBody
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("emails", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (response.IsSuccessStatusCode)
        {
            _logger.LogInformation("Resend email sent to {ToEmail}: {Response}", toEmail, body);
            return (true, null);
        }

        _logger.LogWarning("Resend API error ({StatusCode}): {Body}", (int)response.StatusCode, body);
        return (false, $"Resend ({(int)response.StatusCode}): {body}");
    }
}