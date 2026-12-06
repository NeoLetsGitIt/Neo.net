using System.Text.Json;
using System.Text.Json.Nodes;
using Neo.Data.Files.Serialization;
using Neo.Utilities.IO;

namespace Neo.App.Settings;

/// <summary>앱 로컬 설정 저장소 (사용자 기본 설정, 최근 값 등). 민감 정보는 플랫폼 보안 저장소를 사용할 것.</summary>
public interface ISettingsStore
{
    T? Get<T>(string key, T? defaultValue = default);

    void Set<T>(string key, T value);

    bool Remove(string key);

    Task SaveAsync(CancellationToken cancellationToken = default);
}

/// <summary>JSON 파일 하나에 키-값으로 설정을 저장한다.</summary>
public sealed class JsonFileSettingsStore : ISettingsStore
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _json = JsonDataSerializer.CreateDefaultOptions();
    private readonly object _sync = new();
    private readonly JsonObject _root;

    public JsonFileSettingsStore(string filePath)
    {
        _filePath = filePath;
        _root = File.Exists(filePath)
            ? JsonNode.Parse(File.ReadAllText(filePath)) as JsonObject ?? new JsonObject()
            : new JsonObject();
    }

    public T? Get<T>(string key, T? defaultValue = default)
    {
        lock (_sync)
        {
            return _root.TryGetPropertyValue(key, out var node) && node is not null
                ? node.Deserialize<T>(_json)
                : defaultValue;
        }
    }

    public void Set<T>(string key, T value)
    {
        lock (_sync) _root[key] = JsonSerializer.SerializeToNode(value, _json);
    }

    public bool Remove(string key)
    {
        lock (_sync) return _root.Remove(key);
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        string content;
        lock (_sync) content = _root.ToJsonString(_json);
        return FileHelper.WriteAllTextAtomicAsync(_filePath, content, cancellationToken);
    }
}
