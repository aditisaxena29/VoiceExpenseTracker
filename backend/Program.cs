using System.Net.Http.Headers;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Dapper;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using VoiceTracker.Api.Auth;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Services;
using VoiceTracker.Api.Telemetry;

DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);

var portEnv = Environment.GetEnvironmentVariable("PORT");
if (int.TryParse(portEnv, out var port))
{
    builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(port));
}

builder.AddVoiceTrackerTelemetry();

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

var supabaseUrl = builder.Configuration["Supabase:Url"]?.TrimEnd('/')
    ?? throw new InvalidOperationException("Supabase:Url is missing in configuration.");
var supabaseIssuer = $"{supabaseUrl}/auth/v1";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Fetches OIDC metadata and ECC (P-256) JWKS automatically from /.well-known/openid-configuration
        options.Authority = supabaseIssuer;
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = supabaseIssuer,
            ValidateAudience = true,
            ValidAudience = "authenticated",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            ClockSkew = TimeSpan.FromMinutes(1),
            NameClaimType = "sub"
        };
    });

builder.Services.AddAuthorization(options =>
{
    // Fail-closed: every endpoint requires a valid Supabase JWT unless marked [AllowAnonymous]
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("ai-per-user", httpContext =>
    {
        var partitionKey = httpContext.User.FindFirst("sub")?.Value
            ?? httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173", "http://127.0.0.1:5173"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendPolicy", policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

var defaultConnection = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing.");

builder.Services.AddSingleton<IDbConnectionFactory, DbConnectionFactory>();
builder.Services.AddSingleton<IFinancialRulesEngine, FinancialRulesEngine>();
builder.Services.AddSingleton<ISqlSafetyValidator, SqlSafetyValidator>();
builder.Services.AddScoped<IVoiceIngestionService, VoiceIngestionService>();
builder.Services.AddScoped<ITelegramUpdateHandler, TelegramUpdateHandler>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<ITelegramLinkingService, TelegramLinkingService>();

builder.Services.AddHttpClient<ITranscriptionService, GroqTranscriptionService>(client =>
{
    var groqKey = builder.Configuration["Groq:ApiKey"]
        ?? throw new InvalidOperationException("Groq:ApiKey is missing in configuration.");

    client.BaseAddress = new Uri("https://api.groq.com/openai/v1/");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", groqKey);
    client.Timeout = TimeSpan.FromSeconds(30);
});

Action<HttpClient> configureGemini = client =>
{
    var geminiKey = builder.Configuration["Gemini:ApiKey"]
        ?? throw new InvalidOperationException("Gemini:ApiKey is missing in configuration.");

    client.BaseAddress = new Uri("https://generativelanguage.googleapis.com/v1beta/");
    client.DefaultRequestHeaders.Add("x-goog-api-key", geminiKey);
    client.Timeout = TimeSpan.FromSeconds(30);
};

builder.Services.AddHttpClient<IExtractionService, GeminiExtractionService>(configureGemini);
builder.Services.AddHttpClient<ITextToSqlService, TextToSqlService>(configureGemini);
builder.Services.AddHttpClient<IWeeklyReportService, WeeklyReportService>(configureGemini);

builder.Services.AddHttpClient<ITelegramBotClient, TelegramBotClient>(client =>
{
    client.BaseAddress = new Uri("https://api.telegram.org/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHangfire(cfg => cfg
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(
        options => options.UseNpgsqlConnection(defaultConnection),
        new PostgreSqlStorageOptions
        {
            SchemaName = "hangfire",
            QueuePollInterval = TimeSpan.FromSeconds(15),
            PrepareSchemaIfNecessary = true
        }));

builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = 2;
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.UseHangfireDashboard("/hangfire");
}

using (var scope = app.Services.CreateScope())
{
    var recurringJobs = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
    TimeZoneInfo ist;
    try { ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"); }
    catch
    {
        try { ist = TimeZoneInfo.FindSystemTimeZoneById("India Standard Time"); }
        catch { ist = TimeZoneInfo.Utc; }
    }
    recurringJobs.AddOrUpdate<IWeeklyReportService>(
        "weekly-digest",
        svc => svc.RunScheduledWeeklyDigestsAsync(),
        "0 20 * * 0",
        new RecurringJobOptions { TimeZone = ist });
}

if (app.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("ASPNETCORE_HTTPS_PORT") is not null)
{
    app.UseHttpsRedirection();
}

app.UseCors("FrontendPolicy");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/health", async (IDbConnectionFactory db, CancellationToken ct) =>
{
    try
    {
        await using var conn = await db.OpenAppConnectionAsync(ct);
        await conn.ExecuteScalarAsync<int>("SELECT 1;");
        return Results.Ok(new { status = "healthy", database = "connected", utc = DateTime.UtcNow });
    }
    catch (Exception ex)
    {
        return Results.Json(new { status = "unhealthy", error = ex.Message }, statusCode: 503);
    }
}).AllowAnonymous();

app.MapControllers();

app.Run();