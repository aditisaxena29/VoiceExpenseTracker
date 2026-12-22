using Dapper;
using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Data;
using Microsoft.AspNetCore.Authorization;

namespace VoiceTracker.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[AllowAnonymous]
public sealed class HealthController : ControllerBase
{
    private readonly IDbConnectionFactory _db;

    public HealthController(IDbConnectionFactory db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        await using var appConn = await _db.OpenAppConnectionAsync(ct);
        var appUser = await appConn.ExecuteScalarAsync<string>("SELECT current_user;");

        await using var roConn = await _db.OpenReadOnlyConnectionAsync(ct);
        var roUser = await roConn.ExecuteScalarAsync<string>("SELECT current_user;");

        return Ok(new
        {
            status = "healthy",
            appDbRole = appUser,
            readOnlyDbRole = roUser,
            utcTime = DateTimeOffset.UtcNow
        });
    }
}