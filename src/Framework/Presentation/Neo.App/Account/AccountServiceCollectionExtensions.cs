using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.App.Session;
using Neo.Network.Http;

namespace Neo.App.Account;

public static class AccountServiceCollectionExtensions
{
    /// <summary>
    /// 앱 로그인(회원 API 클라이언트 + LoginViewModel)을 등록한다. 서버는 Neo.Identity 를 쓰는 서비스.
    /// 로그인 화면은 UI 프로젝트가 둔다 (MAUI: Neo.Maui 의 LoginPage).
    /// </summary>
    /// <param name="services">서비스 컬렉션</param>
    /// <param name="apiBaseAddress">서버 주소 (예: "https://heroes.example.com/")</param>
    /// <param name="configure">로그인 후 갈 화면, 소셜 로그인 앱 주소</param>
    public static IServiceCollection AddNeoAppAccount(this IServiceCollection services, string apiBaseAddress, Action<NeoAppAccountOptions> configure)
    {
        var options = new NeoAppAccountOptions();
        configure(options);
        services.AddSingleton(options);

        services.AddNeoApiClient<AccountApiClient>(o =>
        {
            o.BaseAddress = apiBaseAddress;
            o.RetryCount = 1;
        });
        services.TryAddSingleton<IAccessTokenRefresher, AccountTokenRefresher>(); // AuthSession 이 토큰 갱신 · 폐기에 쓴다
        services.AddTransient<LoginViewModel>();
        return services;
    }
}
