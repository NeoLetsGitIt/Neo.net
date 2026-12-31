namespace Neo.Board.Games;

/// <summary>둘이 판 하나를 두고 번갈아 두는 게임(체스 · 장기 · 바둑)의 공통 상태.</summary>
public abstract class DuelState : GameState
{
    /// <summary>먼저 두는 쪽(백 · 초 · 흑)의 자리.</summary>
    public int First;

    /// <summary>둘 차례인 자리.</summary>
    public int Turn;

    /// <summary>무승부를 제안한 자리. 없으면 -1.</summary>
    public int Offer = -1;

    /// <summary>마지막 수 (게임마다 칸 번호들).</summary>
    public int[] Last = [];

    /// <summary>끝난 까닭.</summary>
    public string? Ending;
}

/// <summary>
/// 둘이 두는 게임의 공통 틀: 누가 먼저 둘지 정하기 · 기권 · 무승부 제안. 점수는 이긴 쪽 1, 비기면 둘 다 1 이고
/// 집 수나 남은 말 점수는 <see cref="DuelState.Ending"/> 에 글로 남긴다.
/// </summary>
public abstract class Duel<TState> : BoardGame<TState> where TState : DuelState, new()
{
    /// <summary>서로 비기기로 할 수 있는 게임인지.</summary>
    protected virtual bool CanDraw => true;

    /// <summary>기권 · 무승부 말고 이 게임만의 행동.</summary>
    protected abstract string? Move(TState s, int seat, GameAction a, GameContext ctx);

    protected override void Setup(TState s, GameContext ctx) => s.First = s.Turn = ctx.Rng.Next(2);

    protected override IReadOnlyList<int> Turn(TState s) => [s.Turn];

    protected override string? Play(TState s, int seat, GameAction a, GameContext ctx)
    {
        switch (a.Type)
        {
            case "resign":
                Win(s, 1 - seat, BoardText.Get("duel.resigned", s.Names[seat]));
                return null;
            case "draw" when CanDraw:
                if (s.Offer == seat) return BoardText.Get("duel.draw_already_offered");
                if (s.Offer == 1 - seat) { Draw(s, BoardText.Get("duel.draw_agreed")); return null; }
                s.Offer = seat;
                s.Say(BoardText.Get("duel.draw_offered", s.Names[seat]));
                return null;
        }

        var error = Move(s, seat, a, ctx);
        if (error is null && s.Offer == 1 - seat) s.Offer = -1;   // 받지 않고 두었다
        return error;
    }

    protected static void Win(TState s, int seat, string why)
    {
        s.Ending = why;
        s.Say(why);
        var scores = new int[2];
        scores[seat] = 1;
        s.Finish(scores, [seat]);
    }

    protected static void Draw(TState s, string why)
    {
        s.Ending = why;
        s.Result = new GameResult([1, 1], [0, 1]);
        s.Say(BoardText.Get("duel.draw_because", why));
    }

    /// <summary>가장 높은 값의 수를 고른다. 값이 비슷하면 아무거나 (빈자리를 대신 두는 데 쓴다).</summary>
    protected static T Best<T>(IEnumerable<T> moves, Func<T, double> worth, Random rng) => moves.MaxBy(m => worth(m) + rng.NextDouble())!;
}
