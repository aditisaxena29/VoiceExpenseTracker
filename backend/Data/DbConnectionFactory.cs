using System.Data;
using Npgsql;

namespace VoiceTracker.Api.Data;

public interface IDbConnectionFactory
{
    Task<NpgsqlConnection> OpenAppConnectionAsync(CancellationToken ct = default);
    Task<NpgsqlConnection> OpenReadOnlyConnectionAsync(CancellationToken ct = default);
}

public sealed class DbConnectionFactory : IDbConnectionFactory
{
    private readonly string _appConnString;
    private readonly string _readOnlyConnString;

    public DbConnectionFactory(IConfiguration config)
    {
        var rawApp = config.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing.");
        var rawReadOnly = config.GetConnectionString("ReadOnlySqlConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:ReadOnlySqlConnection is missing.");

        _appConnString = NormalizeConnectionString(rawApp);
        _readOnlyConnString = NormalizeConnectionString(rawReadOnly);
    }

    public async Task<NpgsqlConnection> OpenAppConnectionAsync(CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(_appConnString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task<NpgsqlConnection> OpenReadOnlyConnectionAsync(CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(_readOnlyConnString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static string NormalizeConnectionString(string raw)
    {
        if (!raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        var uri = new Uri(raw);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
            SslMode = SslMode.Require,
            Timeout = 15,
            CommandTimeout = 15
        };

        return builder.ConnectionString;
    }
}