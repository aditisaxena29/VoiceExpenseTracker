using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Auth;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class TelegramController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ITelegramLinkingService _linking;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<TelegramController> _logger;

    public TelegramController(
        IConfiguration config,
        IServiceScopeFactory scopeFactory,
        ITelegramLinkingService linking,
        ICurrentUser currentUser,
        ILogger<TelegramController> logger)
    {
        _config = config;
        _scopeFactory = scopeFactory;
        _linking = linking;
        _currentUser = currentUser;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    public IActionResult Webhook([FromBody] TelegramUpdate update)
    {
        var expectedSecret = _config["Telegram:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(expectedSecret))
        {
            _logger.LogError("Telegram:WebhookSecret is not configured.");
            return StatusCode(500);
        }

        var providedSecret = Request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault() ?? string.Empty;
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSecret);
        var providedBytes = Encoding.UTF8.GetBytes(providedSecret);

        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            _logger.LogWarning("Rejected Telegram webhook with invalid secret token.");
            return Unauthorized();
        }

        // Return 200 OK immediately so Telegram never retries slow voice/LLM requests
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<ITelegramUpdateHandler>();
                await handler.HandleUpdateAsync(update, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception inside background Telegram update task.");
            }
        });

        return Ok();
    }

    [HttpGet("status")]
    public async Task<IActionResult> GetStatus(CancellationToken ct)
    {
        var status = await _linking.GetStatusAsync(_currentUser.UserId, ct);
        return Ok(status);
    }

    [HttpPost("link-code")]
    public async Task<IActionResult> CreateLinkCode(CancellationToken ct)
    {
        try
        {
            var generated = await _linking.GenerateLinkCodeAsync(_currentUser.UserId, ct);
            return Ok(generated);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Failed to generate Telegram link code.");
            return StatusCode(500, new { error = ex.Message });
        }
    }

    [HttpPost("unlink")]
    public async Task<IActionResult> Unlink(CancellationToken ct)
    {
        var unlinked = await _linking.UnlinkByUserIdAsync(_currentUser.UserId, ct);
        return Ok(new { linked = false, wasLinked = unlinked });
    }
}