using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Configuration;

namespace Neo.Web;

public static class NeoRulesExtensions
{
    /// <summary>
    /// 업무 값 파일(rules.json)을 읽고 검사해 <typeparamref name="T"/> 로 등록한다 (싱글톤). 잘못된 값이나 모르는 항목이 있으면 이름을 알리고 시작하지 않는다.
    /// 가장 낮은 순위라 appsettings · 환경 변수 · 명령줄의 "Rules" 가 이긴다 (예: Rules__Items__PageSize=50).
    /// </summary>
    /// <param name="builder">웹 애플리케이션 빌더</param>
    /// <param name="path">콘텐츠 폴더에서의 파일 경로</param>
    /// <param name="section">설정에서의 이름. 파일을 둘 이상 읽을 때만 바꾼다</param>
    public static T AddNeoRules<T>(this WebApplicationBuilder builder, string path = "rules.json", string section = "Rules") where T : class, new()
    {
        var file = new ConfigurationBuilder().AddJsonFile(builder.Environment.ContentRootFileProvider, path, optional: false, reloadOnChange: false).Build();
        builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource
        {
            InitialData = file.AsEnumerable().Where(e => e.Value is not null).Select(e => KeyValuePair.Create($"{section}:{e.Key}", e.Value)).ToList(),
        });

        var rules = builder.Configuration.GetSection(section).Get<T>(o => o.ErrorOnUnknownConfiguration = true) ?? new T();
        NeoRules.Check(rules, path);
        builder.Services.AddSingleton(rules);
        return rules;
    }
}
