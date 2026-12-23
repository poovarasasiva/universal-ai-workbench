using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using UniversalAIWorkbench.AI.Middleware;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.Setup;

internal static class TelemetrySetup
{
    /// <summary>Traces and metrics, and where they are exported. A new exporter goes here.</summary>
    public static void AddWorkbenchTelemetry(this WebApplicationBuilder builder)
    {
        var serviceName = builder.Environment.ApplicationName;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource("UniversalAIWorkbench.AI")
                .AddSource(UniversalAIWorkbench.Application.Observability.WorkbenchTelemetry.ActivitySourceName))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter(TokenUsageTracker.MeterName)
                .AddMeter(UniversalAIWorkbench.Application.Observability.WorkbenchTelemetry.MeterName));

        // OTLP is the vendor-neutral way out: a collector (ADOT for CloudWatch, the OpenTelemetry
        // Collector for Azure Monitor and others) receives it. The destination is the standard
        // OTEL_EXPORTER_OTLP_ENDPOINT variable. On unless Telemetry:Otlp:Enabled is false.
        if (builder.Configuration.GetValue("Telemetry:Otlp:Enabled", true))
        {
            builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddOtlpExporter())
                .WithMetrics(metrics => metrics.AddOtlpExporter());
        }

        // Application Insights as an OpenTelemetry exporter rather than a second SDK alongside it.
        //
        // The alternative - the Application Insights SDK - would mean two instrumentation stacks
        // collecting the same spans, and traces that agree with each other only by coincidence. As an
        // exporter it is a destination for telemetry that is already being produced, so the local and
        // cloud profiles observe exactly the same things and differ only in where it is sent.
        var monitorConnectionString = builder.Configuration[
            $"{AzureOptions.SectionName}:{nameof(AzureOptions.Monitor)}:"
            + $"{nameof(AzureMonitorOptions.ConnectionString)}"];

        if (!string.IsNullOrWhiteSpace(monitorConnectionString))
        {
            builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddAzureMonitorTraceExporter(options =>
                    options.ConnectionString = monitorConnectionString))
                .WithMetrics(metrics => metrics.AddAzureMonitorMetricExporter(options =>
                    options.ConnectionString = monitorConnectionString));
        }
    }
}
