using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>화면의 문구와 앱 이름. 모두 localization/board-live.ko.json 에 있고, 코드에는 키만 둔다 (서버와 웹의 문구 파일과 같은 형식).</summary>
public static class Texts
{
    private static readonly Dictionary<string, string> Catalog = JsonSerializer.Deserialize<Dictionary<string, string>>(FileAccess.GetFileAsString("res://localization/board-live.ko.json"))!;

    public static string Get(string key, params object?[] args)
    {
        var text = Catalog.GetValueOrDefault(key, key);
        return args.Length == 0 ? text : string.Format(text, args);
    }
}
