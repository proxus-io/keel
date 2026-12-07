using Keel.Runtime.Diagnostics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Sample.Host;

/// <summary>
/// OpenTelemetry export of Keel's spans and metrics (<see cref="KeelInstrumentation"/>: ActivitySource / Meter "Keel") plus the
/// ASP.NET Core hosting meters, over OTLP. Off unless <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> (or <c>Keel:Otlp:Endpoint</c>) is set, so the
/// default host pays nothing; the standard <c>OTEL_*</c> variables (service name, headers, protocol) apply.
/// </summary>
public static class Observability
{
    public static void AddKeelOpenTelemetry(this WebApplicationBuilder builder)
    {
        var endpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] ?? builder.Configuration["Keel:Otlp:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint)) return;
        var target = new Uri(endpoint, UriKind.Absolute);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "keel-sample-host"))
            .WithTracing(tracing => tracing
                .AddSource(KeelInstrumentation.Name)
                .AddSource("Microsoft.AspNetCore")
                .AddOtlpExporter(o => o.Endpoint = target))
            .WithMetrics(metrics => metrics
                .AddMeter(KeelInstrumentation.Name)
                .AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel")
                .AddOtlpExporter(o => o.Endpoint = target));
    }
}
