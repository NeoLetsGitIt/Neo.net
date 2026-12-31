using Neo.Client;

namespace NeoWander;

/// <summary>화면의 문구. 글은 모두 localization/*.ko.json 에 있고 코드에는 키만 둔다.</summary>
public static class Texts
{
    private static readonly NeoClientText All = NeoClientText.FromEmbedded(typeof(Texts).Assembly);

    public static string Get(string key, params object?[] args) => All.Get(key, args);

    public static string? Find(string key) => All.Find(key);
}
