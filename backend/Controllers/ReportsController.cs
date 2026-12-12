using Hangfire;
using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Services;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ReportsController : ControllerBase
{
    private readonly IWeeklyReportService _reports;
    private readonly IBackgroundJobClient _jobs;

    public ReportsController(IWeeklyReportService reports, IBackgroundJobClient jobs)
    {
        _reports = reports;
        _jobs = jobs;
    }

    [HttpGet("weekly")]
    public async Task<IActionResult> GetWeekly([FromQuery] int limit = 10, CancellationToken ct = default)
    {
        var items = await _reports.GetRecentReportsAsync(limit, ct: ct);
        return Ok(items);
    }

    [HttpPost("weekly/run")]
    public async Task<IActionResult> RunWeeklyNow(
        [FromQuery] bool sendNotifications = true,
        CancellationToken ct = default)
    {
        var report = await _reports.GenerateAndSendAsync(
            telegramChatId: null,
            sendNotifications: sendNotifications,
            ct: ct);

        return Ok(report);
    }

    [HttpPost("weekly/enqueue")]
    public IActionResult EnqueueWeekly()
    {
        var jobId = _jobs.Enqueue<IWeeklyReportService>(svc => svc.RunScheduledWeeklyDigestsAsync());
        return Accepted(new { jobId, status = "queued" });
    }
}