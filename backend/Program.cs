using System.Net.Http.Headers;
using Dapper;
using Hangfire;
using Hangfire.PostgreSql;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Services;

DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();

var defaultConnection = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is missing.");

builder.Services.AddSingleton<IDbConnectionFactory, DbConnectionFactory>();
builder.Services.AddSingleton<IFinancialRulesEngine, FinancialRulesEngine>();
builder.Services.AddSingleton<ISqlSafetyValidator, SqlSafetyValidator>();
builder.Services.AddScoped<IVoiceIngestionService, VoiceIngestionService>();
builder.Services.AddScoped<ITelegramUpdateHandler, TelegramUpdateHandler>();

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

builder.Services.AddHttpClient<IEmailService, ResendEmailService>(client =>
{
    var resendKey = builder.Configuration["Resend:ApiKey"]
        ?? throw new InvalidOperationException("Resend:ApiKey is missing in configuration.");

    client.BaseAddress = new Uri("https://api.resend.com/");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resendKey);
    client.Timeout = TimeSpan.FromSeconds(20);
});

builder.Services.AddHttpClient<ITelegramBotClient, TelegramBotClient>(client =>
{
    client.BaseAddress = new Uri("https://api.telegram.org/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

// Hangfire backed by Supabase PostgreSQL (tuned for free-tier connection limits)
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
    app.MapOpenApi();
    app.UseHangfireDashboard("/hangfire");
}

// Schedule recurring Weekly Digest every Sunday at 8:00 PM IST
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

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();