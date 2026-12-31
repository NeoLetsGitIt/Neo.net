using System.Runtime.CompilerServices;
using Neo.Core.Localization;

namespace Neo.Board.Games;

/// <summary>rules.json 의 값과 문구로 만들어 두고 쓰는 것. 값이 다른 판끼리는 따로 두고, 문구를 다시 읽으면 새로 만든다.</summary>
internal sealed class Derived<T>(Func<T> make) where T : class
{
    private readonly ConditionalWeakTable<BoardRules, Made> _made = [];

    public T Value
    {
        get
        {
            var (rules, version) = (BoardRules.Current, NeoText.Version);
            if (_made.TryGetValue(rules, out var made) && made.Version == version) return made.Value;
            var value = make();
            _made.AddOrUpdate(rules, new Made(value, version));
            return value;
        }
    }

    private sealed record Made(T Value, int Version);
}
