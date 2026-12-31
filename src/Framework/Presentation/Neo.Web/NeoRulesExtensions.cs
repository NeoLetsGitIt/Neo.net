using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Configuration;
using Neo.Core.Localization;

namespace Neo.Web;

public static class NeoRulesExtensions
{
    /// <summary>
    /// 업무 값 파일(rules.json)을 읽고 검사해 <typeparamref name="T"/> 로 등록한다. 잘못된 값이나 모르는 항목이 있으면 이름을 알리고 시작하지 않는다.
    /// 가장 낮은 순위라 appsettings · 환경 변수 · 명령줄의 "Rules" 가 이긴다 (예: Rules__Items__PageSize=50).
    /// <para>
    /// 실행 중에 <see cref="NeoSettings.Reload"/> 로 다시 읽는다. <typeparamref name="T"/> 는 요청마다(scoped) 받으므로 한 요청은 처음부터 끝까지 같은 값을 쓴다.
    /// 싱글톤에서는 <see cref="NeoRulesFile{T}"/> 를 받아 쓸 때마다 <c>Current</c> 를 읽는다.
    /// </para>
    /// </summary>
    /// <param name="builder">웹 애플리케이션 빌더</param>
    /// <param name="path">콘텐츠 폴더에서의 파일 경로</param>
    /// <param name="section">설정에서의 이름. 파일을 둘 이상 읽을 때만 바꾼다</param>
    /// <returns>시작할 때의 값</returns>
    public static T AddNeoRules<T>(this WebApplicationBuilder builder, string path = "rules.json", string section = "Rules") where T : class, new()
    {
        var file = new NeoRulesFile<T>(builder.Configuration, builder.Environment.ContentRootFileProvider, path, section);
        builder.Configuration.Sources.Insert(0, file.Source);
        file.Prepare().Apply();

        builder.Services.AddSingleton(file);
        builder.Services.AddScoped(_ => file.Current);
        builder.Settings().Add(path, file.Prepare);
        return file.Current;
    }

    /// <summary>
    /// 문구를 등록한다: 어셈블리에 든 것을 바탕으로 깔고, 콘텐츠 폴더의 <paramref name="folder"/> 에 있는 "*.{문화권}.json" 이 그것을 이긴다.
    /// 폴더의 파일은 실행 중에 <see cref="NeoSettings.Reload"/> 로 다시 읽는다. 폴더가 없으면 어셈블리의 것만 쓴다.
    /// 없는 문구 코드와, 바탕 문구에 없는 {자리} 는 잘못으로 알린다. 다른 문구를 등록하는 것들보다 나중에 부른다.
    /// </summary>
    public static WebApplicationBuilder AddNeoTexts(this WebApplicationBuilder builder, string folder = "Localization", params Assembly[] assemblies)
    {
        foreach (var assembly in assemblies) NeoText.AddEmbedded(assembly);
        var path = Path.Combine(builder.Environment.ContentRootPath, folder);
        NeoSettings.Prepared Prepare() => NeoText.PrepareOverrides(path);
        Prepare().Apply();
        builder.Settings().Add(folder, Prepare);
        return builder;
    }

    private static NeoSettings Settings(this WebApplicationBuilder builder)
    {
        if (builder.Services.FirstOrDefault(s => s.ServiceType == typeof(NeoSettings))?.ImplementationInstance is NeoSettings settings) return settings;
        builder.Services.AddSingleton(settings = new NeoSettings());
        return settings;
    }
}
