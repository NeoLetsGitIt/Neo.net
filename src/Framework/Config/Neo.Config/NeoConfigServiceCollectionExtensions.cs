using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Localization;
using Neo.Data;

namespace Neo.Config;

public static class NeoConfigServiceCollectionExtensions
{
    /// <summary>
    /// 설정 Repository · Service · 손으로 쓴 SP(<see cref="IConfigStoredProcedures"/>)를 등록한다.
    /// DB 연결은 따로 등록한다 (예: <c>AddNeoSqlServerConnection(cs, "CommonDB")</c>) — 엔진은 그 연결의 공급자로 정해진다.
    /// </summary>
    /// <param name="connectionName">CommonDB 연결 이름 (없으면 기본 연결)</param>
    public static IServiceCollection AddNeoConfig(this IServiceCollection services, string? connectionName = null)
    {
        NeoText.AddEmbedded(typeof(NeoConfigServiceCollectionExtensions).Assembly, overwrite: false);   // 도메인 오류 문구 (서비스 문구가 이긴다)
        services.AddSingleton(new ConfigDataSource(connectionName ?? DbConnectionNames.Default));
        services.AddConfigGenerated();
        return services;
    }
}
