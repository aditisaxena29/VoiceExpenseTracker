using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Models;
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

    [HttpPost]
    public async Task<IActionResult> CreateHabit([FromBody] CreateHabitRequest request, CancellationToken ct = default)
    {
        try
        {
            var created = await _dashboard.CreateHabitAsync(request, ct);
            return CreatedAtAction(nameof(GetHabits), new { id = created.Id }, created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> UpdateHabit(
        Guid id,
        [FromBody] UpdateHabitRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var updated = await _dashboard.UpdateHabitAsync(id, request, ct);
            return updated is null ? NotFound() : Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("{id:guid}/logs")]
    public async Task<IActionResult> LogHabit(
        Guid id,
        [FromBody] LogHabitRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var log = await _dashboard.LogHabitAsync(id, request, ct);
            return log is null ? NotFound() : Ok(log);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("logs/{logId:guid}")]
    public async Task<IActionResult> DeleteHabitLog(Guid logId, CancellationToken ct = default)
    {
        var deleted = await _dashboard.DeleteHabitLogAsync(logId, ct);
        return deleted ? NoContent() : NotFound();
    }
}