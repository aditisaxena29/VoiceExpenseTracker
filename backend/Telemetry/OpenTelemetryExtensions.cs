using System.Diagnostics;
using System.Diagnostics.Metrics;
using Npgsql;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace VoiceTracker.Api.Telemetry;

public static class AppTelemetry
{
    public const string ServiceName = "VoiceTracker.Api";
    public const string ServiceVersion = "1.0.0";

    public static readonly ActivitySource ActivitySource = new(ServiceName, ServiceVersion);
    public static readonly Meter Meter = new(ServiceName, ServiceVersion);

    public static readonly Counter<long> DashboardQueriesCounter = Meter.CreateCounter<long>(
        "voicetracker.dashboard.queries",
        unit: "{query}",
        description: "Count of dashboard, expense, and habit API requests.");
}

public static class OpenTelemetryExtensions
{
    public static WebApplicationBuilder AddVoiceTrackerTelemetry(this WebApplicationBuilder builder)
    {
        var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"]?.Trim().TrimEnd('/');
        var rawHeaders = builder.Configuration["OpenTelemetry:OtlpHeaders"]?.Trim();

        // Normalize %20 in case the header was copied straight from Grafana's OTEL_EXPORTER_OTLP_HEADERS snippet
        var otlpHeaders = string.IsNullOrWhiteSpace(rawHeaders)
            ? null
            : rawHeaders.Replace("%20", " ", StringComparison.OrdinalIgnoreCase);

        var hasOtlp =
            !string.IsNullOrWhiteSpace(otlpEndpoint) &&
            !string.IsNullOrWhiteSpace(otlpHeaders);

        var resourceBuilder = ResourceBuilder.CreateDefault()
            .AddService(
                serviceName: AppTelemetry.ServiceName,
                serviceVersion: AppTelemetry.ServiceVersion)
            .AddAttributes(new Dictionary<string, object>
            {
                ["deployment.environment"] = builder.Environment.EnvironmentName
            });

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(AppTelemetry.ServiceName, serviceVersion: AppTelemetry.ServiceVersion))
            .WithTracing(tracing =>
            {
                tracing
                    .SetResourceBuilder(resourceBuilder)
                    .AddSource(AppTelemetry.ServiceName)
                    .AddAspNetCoreInstrumentation(opts =>
                    {
                        opts.RecordException = true;
                        opts.Filter = ctx =>
                            !ctx.Request.Path.StartsWithSegments("/hangfire") &&
                            !ctx.Request.Path.StartsWithSegments("/health");
                    })
                    .AddHttpClientInstrumentation(opts => opts.RecordException = true)
                    .AddNpgsql();

                if (hasOtlp)
                {
                    tracing.AddOtlpExporter(opt =>
                    {
                        opt.Endpoint = new Uri($"{otlpEndpoint}/v1/traces");
                        opt.Protocol = OtlpExportProtocol.HttpProtobuf;
                        opt.Headers = otlpHeaders;
                    });
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .SetResourceBuilder(resourceBuilder)
                    .AddMeter(AppTelemetry.ServiceName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();

                if (hasOtlp)
                {
                    metrics.AddOtlpExporter(opt =>
                    {
                        opt.Endpoint = new Uri($"{otlpEndpoint}/v1/metrics");
                        opt.Protocol = OtlpExportProtocol.HttpProtobuf;
                        opt.Headers = otlpHeaders;
                    });
                }
            });

        if (hasOtlp)
        {
            builder.Logging.AddOpenTelemetry(logging =>
            {
                logging.SetResourceBuilder(resourceBuilder);
                logging.IncludeFormattedMessage = true;
                logging.IncludeScopes = true;
                logging.AddOtlpExporter(opt =>
                {
                    opt.Endpoint = new Uri($"{otlpEndpoint}/v1/logs");
                    opt.Protocol = OtlpExportProtocol.HttpProtobuf;
                    opt.Headers = otlpHeaders;
                });
            });
        }

        return builder;
    }
}