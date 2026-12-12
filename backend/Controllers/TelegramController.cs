using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class TelegramController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TelegramController> _logger;

    public TelegramController(
        IConfiguration config,
        IServiceScopeFactory scopeFactory,
        ILogger<TelegramController> logger)
    {
        _config = config;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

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
}