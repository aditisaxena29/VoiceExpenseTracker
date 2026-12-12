using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class DashboardController : ControllerBase
{
    private readonly IDashboardService _dashboard;

    public DashboardController(IDashboardService dashboard) => _dashboard = dashboard;

    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview([FromQuery] string? month = null, CancellationToken ct = default)
    {
        var overview = await _dashboard.GetOverviewAsync(month, ct);
        return Ok(overview);
    }
}