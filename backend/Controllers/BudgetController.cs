using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Models;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class BudgetController : ControllerBase
{
    private readonly IDashboardService _dashboard;

    public BudgetController(IDashboardService dashboard) => _dashboard = dashboard;

    [HttpGet("profile")]
    public async Task<IActionResult> GetProfile(CancellationToken ct = default)
    {
        var profile = await _dashboard.GetBudgetProfileAsync(ct);
        return Ok(profile);
    }

    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile(
        [FromBody] UpdateBudgetProfileRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var updated = await _dashboard.UpdateBudgetProfileAsync(request, ct);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}