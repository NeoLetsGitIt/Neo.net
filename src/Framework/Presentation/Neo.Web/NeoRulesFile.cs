using Microsoft.Extensions.Configuration;
using Neo.Core.Configuration;

namespace Neo.Web;

/// <summary>실행 중에 다시 읽는 업무 값 파일 하나 (<see cref="NeoRulesExtensions.AddNeoRules{T}"/>).</summary>
public sealed class NeoRulesFile<T> where T : class, new()
{
    private readonly IConfigurationRoot _configuration;
    private readonly Func<string> _file;
    private readonly string _path;
    private readonly string _section;
    private readonly FileValues _values = new();
    private volatile Version[] _versions = [];

    internal NeoRulesFile(IConfigurationRoot configuration, Func<string> file, string path, string section)
        => (_configuration, _file, _path, _section) = (configuration, file, path, section);

    /// <summary>지금 값. 다시 읽으면 새 객체로 바뀌므로, 여러 값을 함께 쓸 때는 한 번 받아 두고 쓴다.</summary>
    public T Current => _versions[^1].Rules;

    /// <summary>그때 쓰던 값. 시작과 끝의 요청이 다른 일(게임 한 판 등)을 시작할 때의 값으로 마칠 때 쓴다. 서버를 켜기 전의 때라면 켤 때의 값이다.</summary>
    public T At(DateTime utc) => (_versions.LastOrDefault(v => v.FromUtc <= utc) ?? _versions[0]).Rules;

    private sealed record Version(DateTime FromUtc, T Rules);

    internal IConfigurationSource Source => _values;

    internal NeoSettings.Prepared Prepare()
    {
        var file = new ConfigurationBuilder().AddJsonFile(_file(), optional: false, reloadOnChange: false).Build().AsEnumerable()
            .Where(e => e.Value is not null).ToDictionary(e => $"{_section}:{e.Key}", e => e.Value, StringComparer.OrdinalIgnoreCase);

        // 파일 위에 다른 설정(appsettings · 환경 변수 · 명령줄)을 순서대로 덮는다. 아직 바꾸지 않은 값으로 검사해야 해서 직접 합친다
        var merged = new Dictionary<string, string?>(file, StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _configuration.Providers.Where(p => p != _values)) Overlay(provider, _section, merged);
        var rules = new ConfigurationBuilder().AddInMemoryCollection(merged).Build().GetSection(_section).Get<T>(o => o.ErrorOnUnknownConfiguration = true) ?? new T();
        NeoRules.Check(rules, _path);

        return new(!_values.Same(file), () =>
        {
            _values.Set(file);
            _versions = [.. _versions, new Version(DateTime.UtcNow, rules)];
        });
    }

    private static void Overlay(IConfigurationProvider provider, string path, Dictionary<string, string?> into)
    {
        if (provider.TryGet(path, out var value) && value is not null) into[path] = value;
        foreach (var key in provider.GetChildKeys([], path).Distinct(StringComparer.OrdinalIgnoreCase)) Overlay(provider, $"{path}:{key}", into);
    }

    /// <summary>파일의 값을 IConfiguration 에서도 보이게 한다 (가장 낮은 순위).</summary>
    private sealed class FileValues : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public bool Same(Dictionary<string, string?> data) => data.Count == Data.Count && data.All(e => Data.TryGetValue(e.Key, out var now) && now == e.Value);

        public void Set(Dictionary<string, string?> data)
        {
            Data = data;
            OnReload();
        }
    }
}
