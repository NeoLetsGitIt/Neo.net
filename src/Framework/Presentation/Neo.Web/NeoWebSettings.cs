using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.FileProviders;
using Neo.Core.Configuration;
using Neo.Core.Localization;

namespace Neo.Web;

/// <summary>화면 하나가 열릴 때 받아 갈 값과 문구 (<see cref="NeoRulesExtensions.AddNeoWebSettings"/>).</summary>
public sealed class NeoWebSettings
{
    private static readonly JsonDocumentOptions Read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Write = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string _folder;
    private readonly Func<IReadOnlyDictionary<string, string>> _shipped;
    private volatile string? _json;

    internal NeoWebSettings(string spa, string folder, Func<IReadOnlyDictionary<string, string>> shipped)
        => (Spa, _folder, _shipped) = (spa.Trim('/'), folder, shipped);

    public string Spa { get; }

    /// <summary>{"파일 이름": 내용}. 고친 것이 없으면 null — 화면은 빌드할 때의 값을 쓴다.</summary>
    public string? Json => _json;

    internal static IReadOnlyDictionary<string, string> ReadBase(IFileProvider webRoot, string spa)
    {
        var file = webRoot.GetFileInfo($"{spa.Trim('/')}/settings.base.json");
        if (!file.Exists) return new Dictionary<string, string>();
        using var stream = file.CreateReadStream();
        return JsonNode.Parse(stream)!.AsObject().ToDictionary(e => e.Key, e => e.Value!.ToJsonString());
    }

    /// <param name="isStarting">켤 때는 화면이 모르는 파일을 넘어간다 (화면을 아직 새로 빌드하지 않았어도 서버는 켜지게)</param>
    internal NeoSettings.Prepared Prepare(bool isStarting = false)
    {
        var (files, problems, isEdited, shipped) = (new JsonObject(), new List<string>(), false, _shipped());
        if (!isStarting && Directory.Exists(_folder))
            problems.AddRange(Directory.GetFiles(_folder, "*.json").Select(f => Path.GetFileName(f)).Where(f => !shipped.ContainsKey(f)).Select(f => $"{f}: 지금 화면이 받지 않는 파일입니다 (새로 빌드한 화면이 필요합니다)"));
        foreach (var (name, json) in shipped)
        {
            var path = Path.Combine(_folder, name);
            var original = JsonNode.Parse(json, documentOptions: Read);
            if (!File.Exists(path)) continue;
            try
            {
                var next = JsonNode.Parse(File.ReadAllText(path), documentOptions: Read);
                Compare(original, next, "", problems, name);
                isEdited |= !JsonNode.DeepEquals(original, next);
                files[name] = next;
            }
            catch (JsonException e)
            {
                problems.Add($"{name}: {e.Message}");
            }
        }

        if (problems.Count > 0) throw new InvalidOperationException(string.Join('\n', problems.Select(p => $"web/{Spa}/{p}")));
        var result = isEdited ? files.ToJsonString(Write) : null;
        return new(result != _json, () => _json = result);
    }

    /// <summary>화면은 자기가 아는 항목만 쓴다. 모르는 항목과 종류가 다른 값, 쓸 수 없는 자리는 고치다 생긴 잘못이다. 값의 범위는 보내기 전에 화면의 검사(@neo/settings)가 본다.</summary>
    private static void Compare(JsonNode? known, JsonNode? next, string at, List<string> problems, string file)
    {
        void Problem(string text) => problems.Add($"{file}: {(at == "" ? "" : at + ": ")}{text}");
        var (kind, now) = (Kind(known), Kind(next));
        if (kind != now)
        {
            Problem($"종류가 다릅니다 ({kind} 이어야 하는데 {now})");
            return;
        }

        switch (known)
        {
            case JsonObject own:
                foreach (var (key, value) in next!.AsObject())
                {
                    var path = at == "" ? key : $"{at}.{key}";
                    if (own.TryGetPropertyValue(key, out var old)) Compare(old, value, path, problems, file);
                    else problems.Add($"{file}: {path}: 모르는 항목입니다");
                }

                break;
            case JsonArray { Count: > 0 } list:
                foreach (var (item, i) in next!.AsArray().Select((item, i) => (item, i)))
                    if (Kind(item) != Kind(list[0])) problems.Add($"{file}: {at}.{i}: 종류가 다릅니다 ({Kind(list[0])} 이어야 하는데 {Kind(item)})");
                break;
            case JsonValue when kind == "글":
                if (NeoText.SlotProblem(known.GetValue<string>(), next!.GetValue<string>()) is { } problem) Problem(problem);
                break;
        }
    }

    private static string Kind(JsonNode? node) => node?.GetValueKind() switch
    {
        JsonValueKind.Object => "묶음",
        JsonValueKind.Array => "목록",
        JsonValueKind.String => "글",
        JsonValueKind.Number => "수",
        JsonValueKind.True or JsonValueKind.False => "true/false",
        _ => "빈 값",
    };
}
