using Neo.Client;

namespace NeoBoard;

/// <summary>화면의 문구와 앱 이름. 모두 localization/board-live.ko.json 에 있고, 코드에는 키만 둔다 (서버와 웹의 문구 파일과 같은 형식).</summary>
public static class Texts
{
    private static readonly NeoClientText All = NeoClientText.FromEmbedded(typeof(Texts).Assembly);

    public static string Get(string key, params object?[] args) => All.Get(key, args);
}
