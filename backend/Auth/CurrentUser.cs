using System.Security.Claims;

namespace VoiceTracker.Api.Auth;

public interface ICurrentUser
{
    Guid UserId { get; }
    Guid? TryGetUserId();
    string? Email { get; }
}

public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;

    public Guid UserId => TryGetUserId()
        ?? throw new UnauthorizedAccessException("Authenticated user id claim is missing.");

    public Guid? TryGetUserId()
    {
        var raw = Principal?.FindFirstValue("sub")
            ?? Principal?.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public string? Email => Principal?.FindFirstValue("email")
        ?? Principal?.FindFirstValue(ClaimTypes.Email);
}