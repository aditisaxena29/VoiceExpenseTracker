using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class HabitsController : ControllerBase
{
    private readonly IDashboardService _dashboard;

    public HabitsController(IDashboardService dashboard) => _dashboard = dashboard;

    [HttpGet]
    public async Task<IActionResult> GetHabits([FromQuery] int days = 7, CancellationToken ct = default)
    {
        var items = await _dashboard.GetHabitsAsync(days, ct);
        return Ok(items);
    }
}