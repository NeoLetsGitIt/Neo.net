namespace Neo.Board.Games;

/// <summary>뽑기 한 줄의 결과: 누구(목록 번호) · 이름 · 결과 글 · 걸렸는지.</summary>
public sealed record DrawOutcome(int Entry, string Name, string Text, bool Hit);

public abstract class LuckyDrawState : GameState
{
    /// <summary>뽑을 이름들. 처음에는 방에 있는 사람들이고, 준비하는 사람이 고칠 수 있다.</summary>
    public string[] Entries = [];

    /// <summary>뽑기가 시작된 시각. 준비 중이면 0.</summary>
    public long StartedAt;
}

/// <summary>
/// 뽑기의 공통 틀: 먼저 한 사람이 이름과 상품 · 벌칙을 적고(준비), 시작하면 서버가 결과를 정해 모두에게 같은 장면을 보인다.
/// 이기고 지는 자리가 없고, 결과는 <see cref="Outcome"/> 이다. 혼자서도 이름을 여럿 적어 할 수 있다.
/// </summary>
public abstract class LuckyDraw<TState> : BoardGame<TState> where TState : LuckyDrawState, new()
{
    private static readonly DrawRules Draw = BoardRules.Current.Draw;
    protected static int MostEntries => Draw.MostEntries;
    protected static int TextLength => Draw.TextLength;

    /// <summary>적는 칸의 크기 (화면이 입력을 막는 데 쓴다).</summary>
    protected static object Limits { get; } = new { entries = Draw.MostEntries, name = Draw.NameLength, text = Draw.TextLength };

    protected override void Setup(TState s, GameContext ctx)
        => s.Entries = s.Players > 1 ? [.. s.Names] : [s.Names[0], BoardText.Get("draw.friend_1"), BoardText.Get("draw.friend_2"), BoardText.Get("draw.friend_3")];

    /// <summary>준비하는 자리: 자리를 비우지 않은 맨 앞 사람.</summary>
    protected static int Leader(TState s) => Math.Max(0, Array.IndexOf(s.Away, false));

    protected override IReadOnlyList<int> Turn(TState s) => s.StartedAt == 0 ? [Leader(s)] : [];

    /// <summary>적은 것을 확인해 상태에 옮긴다. 안 되면 까닭.</summary>
    protected abstract string? Configure(TState s, GameAction a);

    /// <summary>결과를 정한다. 이름과 상품은 이미 정해졌다.</summary>
    protected abstract void Begin(TState s, GameContext ctx);

    /// <summary>모두에게 보일 결과 (끝난 뒤에만).</summary>
    protected abstract IReadOnlyList<DrawOutcome> Outcome(TState s);

    protected override string? Play(TState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type != "start") return BoardText.Get("common.unknown_action");
        if (s.StartedAt != 0) return BoardText.Get("common.already_started");
        if (seat != Leader(s)) return BoardText.Get("draw.preparing", s.Names[Leader(s)]);
        var names = a.Texts("names").Select(n => n.Trim()).ToArray();
        if (names.Length < 2 || names.Length > MostEntries) return BoardText.Get("draw.names_count", MostEntries);
        if (names.Any(n => n.Length == 0 || n.Length > Draw.NameLength)) return BoardText.Get("draw.name_length", Draw.NameLength);
        if (names.Distinct().Count() != names.Length) return BoardText.Get("draw.same_name");
        if (Configure(s, a) is { } error) return error;
        s.Entries = names;
        Start(s, ctx);
        return null;
    }

    private void Start(TState s, GameContext ctx)
    {
        s.StartedAt = ctx.Now;
        Begin(s, ctx);
    }

    /// <summary>상품은 비워 두면 기본값, 길면 거절.</summary>
    protected static string? Label(string? text, string fallback) => text?.Trim() is not { Length: > 0 } t ? fallback : t.Length > TextLength ? null : t;

    protected override void Auto(TState s, int seat, GameContext ctx) => Start(s, ctx);

    protected void End(TState s, int[] scores, int[] winners)
    {
        s.Result = new GameResult(scores, winners);
        var hits = Outcome(s).Where(o => o.Hit).Select(o => $"{o.Name}: {o.Text}").ToList();
        s.Say(BoardText.Get("draw.result", hits.Count > 0 ? string.Join(", ", hits) : BoardText.Get("draw.see_all")));
    }

    // 폰에서 잠깐 다른 앱을 보고 와도 저절로 시작하지 않게, 빈자리 대신 두기는 하지 않고 제한 시간만 본다
    protected override void TickCore(TState s, GameContext ctx)
    {
        if (s.StartedAt != 0 || ctx.Now < s.Deadline) return;
        Start(s, ctx);
        Changed(s, ctx);
    }

    protected override long? NextTickCore(TState s) => s.Deadline;

    protected override void Changed(TState s, GameContext ctx)
    {
        base.Changed(s, ctx);
        if (s.Result is null) s.Deadline = s.StartedAt == 0 ? ctx.Now + Draw.SetupMinutes * 60_000L : null;
    }
}
