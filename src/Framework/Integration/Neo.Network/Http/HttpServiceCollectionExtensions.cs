using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Neo.Network.Http;

public sealed class ApiClientOptions
{
    public string BaseAddress { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 30;

    public int RetryCount { get; set; } = 3;

    /// <summary>true 이면 DI 의 ITokenProvider 로 Bearer 토큰을 붙인다.</summary>
    public bool UseBearerToken { get; set; }

    public bool EnableLogging { get; set; } = true;
}

public static class HttpServiceCollectionExtensions
{
    /// <summary>
    /// 타입 지정 API 클라이언트를 등록한다. 파이프라인: CorrelationId → Accept-Language → Bearer(옵션) → Logging → Retry
    /// </summary>
    public static IHttpClientBuilder AddNeoApiClient<TClient>(this IServiceCollection services, Action<ApiClientOptions> configure)
        where TClient : class
    {
        var options = new ApiClientOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.BaseAddress))
            throw new ArgumentException($"{typeof(TClient).Name} 의 BaseAddress 가 필요합니다.");

        services.TryAddTransient<CorrelationIdHandler>();
        services.TryAddTransient<AcceptLanguageHandler>();

        var builder = services.AddHttpClient<TClient>(http =>
        {
            http.BaseAddress = new Uri(options.BaseAddress.EndsWith('/') ? options.BaseAddress : options.BaseAddress + "/");
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        builder.AddHttpMessageHandler<CorrelationIdHandler>();
        builder.AddHttpMessageHandler<AcceptLanguageHandler>();
        if (options.UseBearerToken)
            builder.AddHttpMessageHandler(sp => new BearerTokenHandler(sp.GetRequiredService<ITokenProvider>()));
        if (options.EnableLogging)
            builder.AddHttpMessageHandler(sp => new LoggingHandler(sp.GetRequiredService<ILogger<LoggingHandler>>()));
        if (options.RetryCount > 0)
            builder.AddHttpMessageHandler(() => new RetryHandler(options.RetryCount));

        return builder;
    }
}
