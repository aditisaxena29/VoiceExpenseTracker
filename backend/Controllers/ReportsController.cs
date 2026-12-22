using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using VoiceTracker.Api.Auth;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ReportsController : ControllerBase
{
    private readonly IWeeklyReportService _reports;
    private readonly IBackgroundJobClient _jobs;
    private readonly ICurrentUser _currentUser;

    public ReportsController(
        IWeeklyReportService reports,
        IBackgroundJobClient jobs,
        ICurrentUser currentUser)
    {
        _reports = reports;
        _jobs = jobs;
        _currentUser = currentUser;
    }

    [HttpGet("weekly")]
    public async Task<IActionResult> GetWeekly([FromQuery] int limit = 10, CancellationToken ct = default)
    {
        var items = await _reports.GetRecentReportsForUserAsync(_currentUser.UserId, limit, ct);
        return Ok(items);
    }

    [EnableRateLimiting("ai-per-user")]
    [HttpPost("weekly/run")]
    public async Task<IActionResult> RunWeeklyNow(
        [FromQuery] bool sendNotifications = true,
        CancellationToken ct = default)
    {
        var report = await _reports.GenerateAndSendForUserAsync(
            _currentUser.UserId,
            sendNotifications: sendNotifications,
            ct: ct);

        return Ok(report);
    }

    [EnableRateLimiting("ai-per-user")]
    [HttpPost("weekly/enqueue")]
    public IActionResult EnqueueWeekly()
    {
        var userId = _currentUser.UserId;
        var jobId = _jobs.Enqueue<IWeeklyReportService>(svc => svc.SendScheduledDigestForUserAsync(userId));
        return Accepted(new { jobId, status = "queued" });
    }
}