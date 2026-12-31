using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Neo.Core.Configuration;

namespace Neo.Web;

/// <summary>실행 중에 다시 읽는 업무 값 파일 하나 (<see cref="NeoRulesExtensions.AddNeoRules{T}"/>).</summary>
public sealed class NeoRulesFile<T> where T : class, new()
{
    private readonly IConfigurationRoot _configuration;
    private readonly IFileProvider _files;
    private readonly string _path;
    private readonly string _section;
    private readonly FileValues _values = new();
    private volatile T _current = new();

    internal NeoRulesFile(IConfigurationRoot configuration, IFileProvider files, string path, string section)
        => (_configuration, _files, _path, _section) = (configuration, files, path, section);

    /// <summary>지금 값. 다시 읽으면 새 객체로 바뀌므로, 여러 값을 함께 쓸 때는 한 번 받아 두고 쓴다.</summary>
    public T Current => _current;

    internal IConfigurationSource Source => _values;

    internal NeoSettings.Prepared Prepare()
    {
        var file = new ConfigurationBuilder().AddJsonFile(_files, _path, optional: false, reloadOnChange: false).Build().AsEnumerable()
            .Where(e => e.Value is not null).ToDictionary(e => $"{_section}:{e.Key}", e => e.Value, StringComparer.OrdinalIgnoreCase);

        // 파일 위에 다른 설정(appsettings · 환경 변수 · 명령줄)을 순서대로 덮는다. 아직 바꾸지 않은 값으로 검사해야 해서 직접 합친다
        var merged = new Dictionary<string, string?>(file, StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _configuration.Providers.Where(p => p != _values)) Overlay(provider, _section, merged);
        var rules = new ConfigurationBuilder().AddInMemoryCollection(merged).Build().GetSection(_section).Get<T>(o => o.ErrorOnUnknownConfiguration = true) ?? new T();
        NeoRules.Check(rules, _path);

        return new(!_values.Same(file), () =>
        {
            _values.Set(file);
            _current = rules;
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
