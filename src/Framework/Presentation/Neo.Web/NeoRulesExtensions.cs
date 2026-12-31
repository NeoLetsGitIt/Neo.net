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
    /// 고친 설정 파일을 두는 폴더의 설정 이름 (기본 "settings", 콘텐츠 폴더 기준). 서버와 함께 배포한 파일은 그대로 두고, 여기에 있는 파일이 이긴다:
    /// rules.json, Localization/*.{문화권}.json, prompts/*, web/{화면}/*.json.
    /// </summary>
    public const string SettingsPathKey = "Neo:Settings:Path";

    /// <summary>
    /// 업무 값 파일(rules.json)을 읽고 검사해 <typeparamref name="T"/> 로 등록한다. 잘못된 값이나 모르는 항목이 있으면 이름을 알리고 시작하지 않는다.
    /// 가장 낮은 순위라 appsettings · 환경 변수 · 명령줄의 "Rules" 가 이긴다 (예: Rules__Items__PageSize=50).
    /// <para>
    /// 실행 중에 <see cref="NeoSettings.Reload"/> 로 다시 읽는다. <typeparamref name="T"/> 는 요청마다(scoped) 받으므로 한 요청은 처음부터 끝까지 같은 값을 쓴다.
    /// 싱글톤에서는 <see cref="NeoRulesFile{T}"/> 를 받아 쓸 때마다 <c>Current</c> 를 읽는다.
    /// </para>
    /// </summary>
    /// <param name="builder">웹 애플리케이션 빌더</param>
    /// <param name="path">콘텐츠 폴더(와 설정 폴더)에서의 파일 경로</param>
    /// <param name="section">설정에서의 이름. 파일을 둘 이상 읽을 때만 바꾼다</param>
    /// <returns>시작할 때의 값</returns>
    public static T AddNeoRules<T>(this WebApplicationBuilder builder, string path = "rules.json", string section = "Rules") where T : class, new()
    {
        var edited = Path.Combine(builder.SettingsPath(), path);
        var shipped = Path.Combine(builder.Environment.ContentRootPath, path);
        var file = new NeoRulesFile<T>(builder.Configuration, () => File.Exists(edited) ? edited : shipped, path, section);
        builder.Configuration.Sources.Insert(0, file.Source);
        file.Prepare().Apply();

        builder.Services.AddSingleton(file);
        builder.Services.AddScoped(_ => file.Current);
        builder.NeoSettings().Add(path, file.Prepare);
        return file.Current;
    }

    /// <summary>
    /// 어셈블리에 든 문구(Localization/*.json)를 등록한다. 설정 폴더의 Localization/*.{문화권}.json 이 그것을 이기고, 실행 중에 <see cref="NeoSettings.Reload"/> 로 다시 읽는다.
    /// 없는 문구 코드와, 함께 배포한 문구에 없는 {자리} 는 잘못으로 알린다. 다른 문구를 등록하는 것들보다 나중에 부른다.
    /// </summary>
    public static WebApplicationBuilder AddNeoTexts(this WebApplicationBuilder builder, params Assembly[] assemblies)
    {
        foreach (var assembly in assemblies) NeoText.AddEmbedded(assembly);
        var folder = Path.Combine(builder.SettingsPath(), "Localization");
        NeoText.PrepareOverrides(folder).Apply();
        builder.NeoSettings().Add("Localization", () => NeoText.PrepareOverrides(folder));
        return builder;
    }

    /// <summary>
    /// 화면(@neo/settings 의 <c>live</c>)이 열릴 때 받아 갈 값과 문구. 설정 폴더의 web/{<paramref name="spa"/>}/ 에 있는 파일이 화면을 빌드할 때의 것을 이긴다.
    /// 주소는 <see cref="NeoSettingsEndpoints.MapNeoSettings"/> 가 만든다.
    /// </summary>
    /// <param name="builder">웹 애플리케이션 빌더</param>
    /// <param name="spa">화면의 주소이자 wwwroot 의 폴더</param>
    /// <param name="shipped">화면을 빌드할 때의 파일들 (이름 → JSON). 비우면 빌드 결과의 settings.base.json 을 읽는다</param>
    public static WebApplicationBuilder AddNeoWebSettings(this WebApplicationBuilder builder, string spa = "app", Func<IReadOnlyDictionary<string, string>>? shipped = null)
    {
        var web = new NeoWebSettings(spa, Path.Combine(builder.SettingsPath(), "web", spa), shipped ?? (() => NeoWebSettings.ReadBase(builder.Environment.WebRootFileProvider, spa)));
        web.Prepare(isStarting: true).Apply();
        builder.Services.AddSingleton(web);
        builder.NeoSettings().Add($"web/{spa}", () => web.Prepare());
        return builder;
    }

    /// <summary>고친 설정 파일을 두는 폴더의 전체 경로 (없을 수 있다).</summary>
    public static string SettingsPath(this WebApplicationBuilder builder)
        => Path.GetFullPath(builder.Configuration[SettingsPathKey] ?? "settings", Path.GetFullPath(builder.Environment.ContentRootPath));

    /// <summary>다시 읽을 파일들. 직접 만든 것을 더할 때 <c>Add</c> 를 부른다.</summary>
    public static NeoSettings NeoSettings(this WebApplicationBuilder builder)
    {
        if (builder.Services.FirstOrDefault(s => s.ServiceType == typeof(NeoSettings))?.ImplementationInstance is NeoSettings settings) return settings;
        builder.Services.AddSingleton(settings = new NeoSettings());
        var prompts = new NeoPromptFiles(Path.Combine(builder.Environment.ContentRootPath, "prompts"), Path.Combine(builder.SettingsPath(), "prompts"));
        prompts.Prepare().Apply();
        settings.Add("prompts", prompts.Prepare);
        return settings;
    }
}
