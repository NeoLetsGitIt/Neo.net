using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Neo.Core.Diagnostics;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.OpenTelemetry;

namespace Neo.Observability;

/// <summary>appsettings 의 "Neo:Observability" 섹션.</summary>
public sealed class ObservabilityOptions
{
    public const string SectionName = "Neo:Observability";

    /// <summary>서비스 이름 (로그 속성·트레이스 리소스). 비우면 진입 어셈블리 이름.</summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// OTLP 수집기 주소 (예: http://localhost:4317 — Aspire 대시보드, Jaeger, Grafana Alloy, OTel Collector).
    /// 지정하면 로그·트레이스·메트릭을 모두 이 주소로 보낸다.
    /// </summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary>OTLP 프로토콜: "grpc"(기본, 4317) 또는 "http"(4318).</summary>
    public string OtlpProtocol { get; set; } = "grpc";

    /// <summary>트레이스/메트릭을 콘솔에 출력 (로컬 디버깅용).</summary>
    public bool ConsoleExporter { get; set; }

    /// <summary>롤링 로그 파일 경로 (예: "logs/app-.log"). 비우면 파일 로그 미사용.</summary>
    public string? LogFilePath { get; set; }

    /// <summary>추가로 수집할 ActivitySource 이름 (서비스 자체 계측).</summary>
    public string[] AdditionalSources { get; set; } = Array.Empty<string>();

    /// <summary>추가로 수집할 Meter 이름 (서비스 자체 지표). Neo.* 는 기본으로 수집한다.</summary>
    public string[] AdditionalMeters { get; set; } = Array.Empty<string>();
}

public static class ObservabilityExtensions
{
    private const string ConsoleTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}{NewLine}  {Message:lj} {CorrelationId}{NewLine}{Exception}";

    /// <summary>
    /// Serilog(구조화 로그) + OpenTelemetry(분산 추적·메트릭)을 구성한다.
    /// - 로그: 콘솔(기본) + 파일(옵션) + OTLP(옵션). "Serilog" 설정 섹션으로 세부 조정 가능.
    /// - 추적: ASP.NET Core, HttpClient, Neo 디스패처
    /// - 메트릭: ASP.NET Core, HttpClient, .NET 런타임
    /// </summary>
    public static TBuilder AddNeoObservability<TBuilder>(this TBuilder builder, Action<ObservabilityOptions>? configure = null)
        where TBuilder : IHostApplicationBuilder
    {
        var options = builder.Configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        configure?.Invoke(options);
        var serviceName = options.ServiceName ?? Assembly.GetEntryAssembly()?.GetName().Name ?? "neo-service";
        var serviceVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.0.0";

        builder.Services.AddSingleton(options);

        // ── 로그 (Serilog) ───────────────────────────────────────────
        var hasConfiguredSinks = builder.Configuration.GetSection("Serilog:WriteTo").Exists();
        builder.Services.AddSerilog((services, logger) =>
        {
            logger
                .ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Service", serviceName)
                .Enrich.WithProperty("Environment", builder.Environment.EnvironmentName);

            if (!hasConfiguredSinks)
                logger.WriteTo.Console(outputTemplate: ConsoleTemplate);

            if (!string.IsNullOrWhiteSpace(options.LogFilePath))
                logger.WriteTo.File(options.LogFilePath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14, shared: true);

            if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint))
            {
                logger.WriteTo.OpenTelemetry(otlp =>
                {
                    otlp.Endpoint = options.OtlpEndpoint;
                    otlp.Protocol = IsHttp(options) ? OtlpProtocol.HttpProtobuf : OtlpProtocol.Grpc;
                    otlp.ResourceAttributes = new Dictionary<string, object>
                    {
                        ["service.name"] = serviceName,
                        ["service.version"] = serviceVersion,
                    };
                });
            }
        });

        // ── 추적 / 메트릭 (OpenTelemetry) ─────────────────────────────
        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName, serviceVersion: serviceVersion)
                .AddAttributes(new Dictionary<string, object> { ["deployment.environment"] = builder.Environment.EnvironmentName }));

        otel.WithTracing(tracing =>
        {
            tracing
                .AddSource(NeoDiagnostics.SourceName)
                .AddSource(options.AdditionalSources)
                .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation();

            if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint)) tracing.AddOtlpExporter(o => ConfigureOtlp(o, options));
            if (options.ConsoleExporter) tracing.AddConsoleExporter();
        });

        otel.WithMetrics(metrics =>
        {
            metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                // Neo 프레임워크 미터 (예: Neo.World — 존 틱 시간 · 초과 · 존별 인원 · 송신 바이트) + 서비스가 더한 미터
                .AddMeter("Neo.*")
                .AddMeter(options.AdditionalMeters);

            if (!string.IsNullOrWhiteSpace(options.OtlpEndpoint)) metrics.AddOtlpExporter(o => ConfigureOtlp(o, options));
            if (options.ConsoleExporter) metrics.AddConsoleExporter();
        });

        return builder;
    }

    /// <summary>HTTP 요청 한 건당 요약 로그 한 줄 (메서드, 경로, 상태, 소요 시간).</summary>
    public static IApplicationBuilder UseNeoRequestLogging(this IApplicationBuilder app)
        => app.UseSerilogRequestLogging(o =>
        {
            o.GetLevel = (ctx, _, ex) =>
                ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
                : ctx.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
                : LogEventLevel.Information;
        });

    private static bool IsHttp(ObservabilityOptions options)
        => options.OtlpProtocol.Equals("http", StringComparison.OrdinalIgnoreCase);

    private static void ConfigureOtlp(OpenTelemetry.Exporter.OtlpExporterOptions exporter, ObservabilityOptions options)
    {
        exporter.Endpoint = new Uri(options.OtlpEndpoint!);
        exporter.Protocol = IsHttp(options)
            ? OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf
            : OpenTelemetry.Exporter.OtlpExportProtocol.Grpc;
    }
}
