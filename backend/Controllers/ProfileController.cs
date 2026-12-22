using Dapper;
using Microsoft.AspNetCore.Mvc;
using VoiceTracker.Api.Auth;
using VoiceTracker.Api.Data;

namespace VoiceTracker.Api.Controllers;

public sealed record UpdateProfileRequest(
    string DisplayName,
    string Timezone,
    bool WeeklyDigestEnabled);

[ApiController]
[Route("api/profile")]
public sealed class ProfileController : ControllerBase
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _currentUser;

    public ProfileController(IDbConnectionFactory db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    [HttpGet]
    public async Task<IActionResult> GetProfile(CancellationToken ct)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<UserProfileRow>(
            """
            SELECT id, email, display_name, currency, timezone,
                   weekly_digest_enabled, telegram_chat_id, telegram_username, created_at
            FROM public.users
            WHERE id = @UserId;
            """,
            new { UserId = _currentUser.UserId });

        if (row is null)
            return NotFound(new { error = "User profile not found." });

        return Ok(MapProfile(row));
    }

    [HttpPut]
    public async Task<IActionResult> UpdateProfile(
        [FromBody] UpdateProfileRequest request,
        CancellationToken ct)
    {
        var displayName = request.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 80)
            return BadRequest(new { error = "Display name must be between 1 and 80 characters." });

        var timezone = request.Timezone?.Trim();
        if (string.IsNullOrWhiteSpace(timezone) || !IsValidTimeZone(timezone))
            return BadRequest(new { error = $"Invalid timezone '{timezone}'." });

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var updated = await conn.QuerySingleOrDefaultAsync<UserProfileRow>(
            """
            UPDATE public.users
            SET display_name = @DisplayName,
                timezone = @Timezone,
                weekly_digest_enabled = @WeeklyDigestEnabled,
                updated_at = NOW()
            WHERE id = @UserId
            RETURNING id, email, display_name, currency, timezone,
                      weekly_digest_enabled, telegram_chat_id, telegram_username, created_at;
            """,
            new
            {
                UserId = _currentUser.UserId,
                DisplayName = displayName,
                Timezone = timezone,
                request.WeeklyDigestEnabled
            });

        if (updated is null)
            return NotFound(new { error = "User profile not found." });

        return Ok(MapProfile(updated));
    }

    [HttpDelete]
    public async Task<IActionResult> ClearAccountData(CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await conn.ExecuteAsync("DELETE FROM public.expenses WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.habit_logs WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.habits WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.inbound_messages WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.sql_query_audit WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.weekly_reports WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.budget_profiles WHERE user_id = @UserId;", new { UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM public.telegram_link_codes WHERE user_id = @UserId;", new { UserId = userId }, tx);

        await conn.ExecuteAsync(
            """
            UPDATE public.users
            SET telegram_chat_id = NULL,
                telegram_username = NULL,
                weekly_digest_enabled = false,
                updated_at = NOW()
            WHERE id = @UserId;
            """,
            new { UserId = userId },
            tx);

        await tx.CommitAsync(ct);
        return NoContent();
    }

    private static object MapProfile(UserProfileRow row) => new
    {
        id = row.Id,
        email = row.Email,
        displayName = row.DisplayName,
        currency = row.Currency?.Trim() ?? "INR",
        timezone = row.Timezone,
        weeklyDigestEnabled = row.WeeklyDigestEnabled,
        telegramLinked = row.TelegramChatId is not null,
        telegramUsername = row.TelegramUsername,
        createdAt = row.CreatedAt
    };

    private static bool IsValidTimeZone(string tzId)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class UserProfileRow
    {
        public Guid Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string? Currency { get; set; }
        public string Timezone { get; set; } = "Asia/Kolkata";
        public bool WeeklyDigestEnabled { get; set; }
        public long? TelegramChatId { get; set; }
        public string? TelegramUsername { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
    }
}