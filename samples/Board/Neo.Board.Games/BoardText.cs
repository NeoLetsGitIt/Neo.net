using Neo.Core.Localization;

namespace Neo.Board.Games;

/// <summary>보드게임의 이름과 문구. 언어마다 Localization/board.&lt;언어&gt;.json 하나이고, 코드에는 키만 둔다.</summary>
internal static class BoardText
{
    static BoardText() => NeoText.AddEmbedded(typeof(BoardText).Assembly);

    internal static string Get(string key, params object?[] args) => NeoText.Get(key, args);
}
