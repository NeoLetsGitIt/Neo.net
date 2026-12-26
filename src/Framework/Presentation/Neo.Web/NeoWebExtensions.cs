using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Localization;
using Neo.Core.Localization;
using Neo.Web.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi.Models;
using Neo.Core.Abstractions;
using Neo.Core.DependencyInjection;
using Neo.Infrastructure.Idempotency;
using Neo.Web.Errors;
using Neo.Web.Idempotency;
using Neo.Web.RateLimiting;
using Neo.Web.Theming;
using Neo.Web.Versioning;
using Neo.Web.Middleware;
using Neo.Web.Security;

namespace Neo.Web;

public static class NeoWebExtensions
{
    private const string CorsPolicyName = "Neo.Cors";

    /// <summary>
    /// 웹 서비스 공통 구성: 현재 사용자, ProblemDetails, 전역 예외 처리, 헬스 체크, CORS, Swagger, 인증/인가.
    /// 설정은 "Neo:Web" 섹션에서 읽고 configure 로 덮어쓸 수 있다.
    /// </summary>
    public static WebApplicationBuilder AddNeoWeb(this WebApplicationBuilder builder, Action<NeoWebOptions>? configure = null)
    {
        var options = builder.Configuration.GetSection(NeoWebOptions.SectionName).Get<NeoWebOptions>() ?? new NeoWebOptions();
        configure?.Invoke(options);

        var services = builder.Services;
        services.AddSingleton(options);
        services.AddNeoCore();
        services.AddHttpContextAccessor();
        services.TryAddScoped<CurrentPrincipalAccessor>();
        services.Replace(ServiceDescriptor.Scoped<ICurrentUser, HttpContextCurrentUser>());

        // Razor 가 한글을 &#xD0A4; 같은 엔티티로 바꾸지 않고 그대로 출력하게 한다.
        services.AddWebEncoders(o => o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));

        services.AddProblemDetails();
        services.AddExceptionHandler<NeoExceptionHandler>();
        services.AddHealthChecks();
        services.AddAuthentication();
        services.AddAuthorization();
        services.AddAntiforgery();

        // 게임 · 앱 보호: Idempotency-Key 저장소(기본 메모리, AddNeoRedis 가 Redis 로), 요청 제한(켰을 때만)
        services.TryAddSingleton<IIdempotencyStore>(_ => new InMemoryIdempotencyStore());
        if (options.RateLimit.Enabled)
            NeoRateLimiting.Add(services, options);
        if (options.ClientVersion.Enabled)
            options.ClientVersion.ParseMinimum();   // 잘못된 버전 설정은 시작할 때 알린다

        // 다국어: 프레임워크 기본 카탈로그(Neo.Core 내장) + 서비스 카탈로그(Resources/*.{문화권}.json)
        NeoText.DefaultCulture = options.DefaultCulture;
        NeoText.AddJsonDirectory(Path.Combine(builder.Environment.ContentRootPath, options.LocalizationPath));
        services.AddLocalization();
        services.Replace(ServiceDescriptor.Singleton<IStringLocalizerFactory, NeoStringLocalizerFactory>());
        services.Configure<RequestLocalizationOptions>(o =>
        {
            var cultures = options.SupportedCultures.Select(c => new CultureInfo(c)).ToList();
            o.DefaultRequestCulture = new RequestCulture(options.DefaultCulture);
            o.SupportedCultures = cultures;
            o.SupportedUICultures = cultures;
            o.ApplyCurrentCultureToResponseHeaders = true;
        });

        // 화면 테마: "Neo:Theme:Name" (기본 gallery). 설정이 바뀌면 서버를 다시 켜지 않아도 다음 화면부터 바뀐다
        services.AddNeoTheming(builder.Configuration);

        if (!string.IsNullOrWhiteSpace(options.DataProtectionKeysPath))
        {
            var dataProtection = services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(options.DataProtectionKeysPath));
            if (!string.IsNullOrWhiteSpace(options.DataProtectionApplicationName))
                dataProtection.SetApplicationName(options.DataProtectionApplicationName);
        }

        if (options.UseForwardedHeaders)
        {
            services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                // 컨테이너 네트워크의 프록시 주소는 미리 알 수 없으므로 목록을 비운다 (앱 포트를 외부에 직접 노출하지 말 것).
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();
            });
        }

        if (options.CorsOrigins.Length > 0)
        {
            services.AddCors(cors => cors.AddPolicy(CorsPolicyName, policy =>
                policy.WithOrigins(options.CorsOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
        }

        if (options.EnableSwagger)
        {
            services.AddEndpointsApiExplorer();
            services.AddSwaggerGen(swagger =>
            {
                swagger.SwaggerDoc("v1", new OpenApiInfo { Title = options.ApiTitle, Version = "v1" });
                // TS 클라이언트 생성(orval)이 C# 의 null 허용 여부를 그대로 따르도록 한다 (string → 필수, string? → null 허용).
                swagger.SupportNonNullableReferenceTypes();
                swagger.SchemaFilter<OpenApi.RequiredPropertiesSchemaFilter>();
                swagger.SchemaFilter<OpenApi.EnumNamesSchemaFilter>();   // enum 이름 → TS 상수 이름 (x-enum-varnames)
                swagger.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Description = "JWT 액세스 토큰",
                });
                swagger.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = Array.Empty<string>(),
                });
            });
        }

        return builder;
    }

    /// <summary>
    /// 표준 미들웨어 파이프라인. 순서: CorrelationId → 예외 처리 → HSTS/HTTPS → 정적 파일 → 라우팅 → CORS → 인증 → 인가.
    /// 이후 앱에서 MapControllerRoute / MapControllers 를 호출한다.
    /// </summary>
    public static WebApplication UseNeoWeb(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<NeoWebOptions>();

        if (options.UseForwardedHeaders)
            app.UseForwardedHeaders();

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseRequestLocalization();
        app.UseExceptionHandler(options.ErrorPagePath is null
            ? new ExceptionHandlerOptions()
            : new ExceptionHandlerOptions { ExceptionHandlingPath = options.ErrorPagePath });
        app.UseStatusCodePages();

        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }

        if (options.EnableSwagger && (app.Environment.IsDevelopment() || options.SwaggerInProduction))
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        app.UseStaticFiles();
        app.UseRouting();

        if (options.CorsOrigins.Length > 0)
            app.UseCors(CorsPolicyName);

        // 오래된 클라이언트는 인증 전에 돌려보낸다 (CORS 뒤 — 426 응답에도 CORS 헤더가 붙게)
        if (options.ClientVersion.Enabled)
            app.UseMiddleware<ClientVersionMiddleware>();

        app.UseAuthentication();
        app.UseMiddleware<UserAccessGuardMiddleware>();   // 제재 등 (IUserAccessGuard 가 없으면 그냥 지나간다)
        app.UseAuthorization();

        if (options.RateLimit.Enabled)
            app.UseRateLimiter();   // 사용자별로 세려면 인증 뒤

        app.UseMiddleware<IdempotencyMiddleware>();   // [Idempotent] · RequireIdempotency 엔드포인트에만
        app.UseAntiforgery();

        app.MapHealthChecks(options.HealthCheckPath);
        app.MapNeoCultureSwitch(options.SupportedCultures);
        app.MapNeoTheme();   // /neo/theme.css
        return app;
    }
}
