using System.Net.Http.Headers;
using Dapper;
using VoiceTracker.Api.Data;
using VoiceTracker.Api.Services;

DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();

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

builder.Services.AddHttpClient<ITelegramBotClient, TelegramBotClient>(client =>
{
    client.BaseAddress = new Uri("https://api.telegram.org/");
    client.Timeout = TimeSpan.FromSeconds(30);
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();