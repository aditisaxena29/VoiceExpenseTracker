using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ExpensesController : ControllerBase
{
    private readonly IDashboardService _dashboard;

    public ExpensesController(IDashboardService dashboard) => _dashboard = dashboard;

    [HttpGet]
    public async Task<IActionResult> GetExpenses(
        [FromQuery] string? bucket = null,
        [FromQuery] string? category = null,
        [FromQuery] string? search = null,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int limit = 50,
        [FromQuery] int offset = 0,
        CancellationToken ct = default)
    {
        var page = await _dashboard.GetExpensesAsync(bucket, category, search, from, to, limit, offset, ct);
        return Ok(page);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteExpense(Guid id, CancellationToken ct = default)
    {
        var deleted = await _dashboard.DeleteExpenseAsync(id, ct);
        return deleted ? NoContent() : NotFound();
    }
}