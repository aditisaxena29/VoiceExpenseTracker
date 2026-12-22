using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using VoiceTracker.Api.Data;

namespace VoiceTracker.Api.Services;

public sealed record TelegramLinkStatus(bool Linked, string? Username);

public sealed record GeneratedLinkCode(
    string Code,
    string DeepLink,
    string BotUsername,
    DateTimeOffset ExpiresAt);

public enum LinkTelegramOutcome
{
    Linked,
    AlreadyLinkedToSameAccount,
    InvalidOrExpired,
    ChatAlreadyLinkedToAnotherAccount
}

public sealed record LinkTelegramResult(
    LinkTelegramOutcome Outcome,
    string? DisplayName = null);

public interface ITelegramLinkingService
{
    Task<TelegramLinkStatus> GetStatusAsync(Guid userId, CancellationToken ct = default);
    Task<GeneratedLinkCode> GenerateLinkCodeAsync(Guid userId, CancellationToken ct = default);
    Task<LinkTelegramResult> TryLinkAsync(string rawToken, long chatId, string? username, CancellationToken ct = default);
    Task<bool> UnlinkByUserIdAsync(Guid userId, CancellationToken ct = default);
    Task<bool> UnlinkByChatIdAsync(long chatId, CancellationToken ct = default);
}

public sealed class TelegramLinkingService : ITelegramLinkingService
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    private static readonly Regex HexTokenRegex = new(
        @"^[a-fA-F0-9]{16,64}$",
        RegexOptions.Compiled);

    private readonly IDbConnectionFactory _db;
    private readonly IConfiguration _config;

    public TelegramLinkingService(IDbConnectionFactory db, IConfiguration config)
    {
        _db = db;
        _config = config;
    }

    public async Task<TelegramLinkStatus> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<TelegramLinkRow>(
            """
            SELECT telegram_chat_id, telegram_username
            FROM public.users
            WHERE id = @UserId;
            """,
            new { UserId = userId })
            ?? throw new UnauthorizedAccessException("User profile not found for authenticated account.");

        return new TelegramLinkStatus(
            Linked: row.TelegramChatId is not null,
            Username: row.TelegramUsername);
    }

    public async Task<GeneratedLinkCode> GenerateLinkCodeAsync(Guid userId, CancellationToken ct = default)
    {
        var botUsername = _config["Telegram:BotUsername"]?.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(botUsername))
            throw new InvalidOperationException("Telegram:BotUsername is not configured.");

        var rawToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var codeHash = HashToken(rawToken);
        var expiresAt = DateTimeOffset.UtcNow.Add(CodeLifetime);

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var exists = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM public.users WHERE id = @UserId);",
            new { UserId = userId },
            tx);

        if (!exists)
            throw new UnauthorizedAccessException("User profile not found for authenticated account.");

        // Replace any previous unused link codes for this user
        await conn.ExecuteAsync(
            """
            DELETE FROM public.telegram_link_codes
            WHERE user_id = @UserId AND used_at IS NULL;
            """,
            new { UserId = userId },
            tx);

        await conn.ExecuteAsync(
            """
            INSERT INTO public.telegram_link_codes (code_hash, user_id, expires_at)
            VALUES (@CodeHash, @UserId, @ExpiresAt);
            """,
            new { CodeHash = codeHash, UserId = userId, ExpiresAt = expiresAt },
            tx);

        await tx.CommitAsync(ct);

        var deepLink = $"https://t.me/{botUsername}?start=link_{rawToken}";
        return new GeneratedLinkCode(rawToken, deepLink, botUsername, expiresAt);
    }

    public async Task<LinkTelegramResult> TryLinkAsync(
        string rawToken,
        long chatId,
        string? username,
        CancellationToken ct = default)
    {
        var token = rawToken.Trim();
        if (token.StartsWith("link_", StringComparison.OrdinalIgnoreCase))
        {
            token = token[5..];
        }

        if (!HexTokenRegex.IsMatch(token))
            return new LinkTelegramResult(LinkTelegramOutcome.InvalidOrExpired);

        var codeHash = HashToken(token.ToLowerInvariant());
        var cleanUsername = string.IsNullOrWhiteSpace(username) ? null : username.Trim().TrimStart('@');

        await using var conn = await _db.OpenAppConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        try
        {
            var targetUserId = await conn.ExecuteScalarAsync<Guid?>(
                """
                SELECT user_id
                FROM public.telegram_link_codes
                WHERE code_hash = @CodeHash
                  AND used_at IS NULL
                  AND expires_at > NOW()
                FOR UPDATE;
                """,
                new { CodeHash = codeHash },
                tx);

            if (targetUserId is null)
            {
                await tx.RollbackAsync(ct);
                return new LinkTelegramResult(LinkTelegramOutcome.InvalidOrExpired);
            }

            var existingOwnerId = await conn.ExecuteScalarAsync<Guid?>(
                """
                SELECT id
                FROM public.users
                WHERE telegram_chat_id = @ChatId
                FOR UPDATE;
                """,
                new { ChatId = chatId },
                tx);

            if (existingOwnerId is not null && existingOwnerId != targetUserId)
            {
                await tx.RollbackAsync(ct);
                return new LinkTelegramResult(LinkTelegramOutcome.ChatAlreadyLinkedToAnotherAccount);
            }

            var consumedUserId = await conn.ExecuteScalarAsync<Guid?>(
                """
                UPDATE public.telegram_link_codes
                SET used_at = NOW()
                WHERE code_hash = @CodeHash
                  AND used_at IS NULL
                  AND expires_at > NOW()
                RETURNING user_id;
                """,
                new { CodeHash = codeHash },
                tx);

            if (consumedUserId is null)
            {
                await tx.RollbackAsync(ct);
                return new LinkTelegramResult(LinkTelegramOutcome.InvalidOrExpired);
            }

            var displayName = await conn.ExecuteScalarAsync<string?>(
                """
                UPDATE public.users
                SET telegram_chat_id = @ChatId,
                    telegram_username = @Username,
                    updated_at = NOW()
                WHERE id = @UserId
                RETURNING display_name;
                """,
                new { ChatId = chatId, Username = cleanUsername, UserId = consumedUserId.Value },
                tx);

            await tx.CommitAsync(ct);

            return new LinkTelegramResult(
                Outcome: existingOwnerId == targetUserId
                    ? LinkTelegramOutcome.AlreadyLinkedToSameAccount
                    : LinkTelegramOutcome.Linked,
                DisplayName: displayName);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return new LinkTelegramResult(LinkTelegramOutcome.ChatAlreadyLinkedToAnotherAccount);
        }
    }

    public async Task<bool> UnlinkByUserIdAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var updated = await conn.ExecuteAsync(
            """
            UPDATE public.users
            SET telegram_chat_id = NULL,
                telegram_username = NULL,
                updated_at = NOW()
            WHERE id = @UserId
              AND telegram_chat_id IS NOT NULL;
            """,
            new { UserId = userId });

        return updated > 0;
    }

    public async Task<bool> UnlinkByChatIdAsync(long chatId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAppConnectionAsync(ct);
        var updated = await conn.ExecuteAsync(
            """
            UPDATE public.users
            SET telegram_chat_id = NULL,
                telegram_username = NULL,
                updated_at = NOW()
            WHERE telegram_chat_id = @ChatId;
            """,
            new { ChatId = chatId });

        return updated > 0;
    }

    private static string HashToken(string rawToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed class TelegramLinkRow
    {
        public long? TelegramChatId { get; set; }
        public string? TelegramUsername { get; set; }
    }
}