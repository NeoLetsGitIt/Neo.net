namespace Neo.Board.Games;

/// <summary>숫자 타일 하나: 0–11, 조커는 -1.</summary>
public sealed class CodeTile
{
    public int Number;
    public bool Black;
    public bool Open;
}

public sealed class SecretCodeState : GameState
{
    public List<CodeTile>[] Rows = [];
    public List<CodeTile> Pool = [];

    /// <summary>자리를 정하지 않은 조커들 (주인만 놓는다).</summary>
    public List<CodeTile>[] Loose = [];

    public int Turn;

    /// <summary>setup(처음 조커 놓기) · draw · place(뽑은 조커 놓기) · guess · more(맞힌 뒤 계속?) · penalty(더미가 비었을 때 틀림)</summary>
    public string Phase = "setup";

    /// <summary>이번 차례에 뽑은 타일의 위치 (없으면 -1). 틀리면 이것을 공개한다.</summary>
    public int Fresh = -1;

    public List<int> OutOrder = [];

    /// <summary>마지막 추리: [추리한 자리, 상대, 위치, 숫자, 맞음].</summary>
    public int[]? LastGuess;
}

/// <summary>비밀 코드: 숫자 순서로 세운 상대 타일을 추리한다. 왼쪽이 작고, 같은 숫자면 검정이 왼쪽. 조커는 아무 데나.</summary>
public sealed class SecretCode : BoardGame<SecretCodeState>
{
    public override GameInfo Info { get; } = new("secret-code", "비밀 코드", "상대가 세워 둔 타일의 숫자를 추리해 모두 밝혀내세요.", 2, 4, false);

    protected override int TurnSeconds => 75;

    protected override IReadOnlyList<int> Turn(SecretCodeState s)
        => s.Phase == "setup" ? [.. Enumerable.Range(0, s.Players).Where(i => s.Loose[i].Count > 0)] : [s.Turn];

    protected override void Setup(SecretCodeState s, GameContext ctx)
    {
        s.Pool = ctx.Rng.Shuffled(Enumerable.Range(-1, 13).SelectMany(n => new[] { new CodeTile { Number = n, Black = true }, new CodeTile { Number = n } }));
        s.Rows = [.. s.Names.Select(_ => new List<CodeTile>())];
        s.Loose = [.. s.Names.Select(_ => new List<CodeTile>())];
        for (var seat = 0; seat < s.Players; seat++)
        {
            for (var i = 0; i < (s.Players == 4 ? 3 : 4); i++)
            {
                var tile = s.Pool.Pop();
                if (tile.Number < 0) s.Loose[seat].Add(tile);
                else Insert(s.Rows[seat], tile);
            }
        }

        s.Turn = ctx.Rng.Next(s.Players);
        if (s.Loose.All(l => l.Count == 0)) s.Phase = "draw";
    }

    private static int Key(CodeTile t) => t.Number * 2 + (t.Black ? 0 : 1);

    private static int Insert(List<CodeTile> row, CodeTile tile)
    {
        var at = row.FindIndex(t => t.Number >= 0 && Key(t) > Key(tile));
        if (at < 0) at = row.Count;
        row.Insert(at, tile);
        return at;
    }

    private static bool Alive(SecretCodeState s, int seat) => s.Rows[seat].Any(t => !t.Open) || s.Loose[seat].Count > 0;

    protected override string? Play(SecretCodeState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type == "place" && (s.Phase is "setup" or "place"))
        {
            if (s.Loose[seat].Count == 0) return "놓을 조커가 없습니다.";
            var at = a.Need("index");
            if (at < 0 || at > s.Rows[seat].Count) return "그 자리에는 놓을 수 없습니다.";
            PlaceJoker(s, seat, at);
            return null;
        }

        if (s.Phase == "setup") return "모두 조커를 놓을 때까지 기다리세요.";
        if (s.Turn != seat) return "내 차례가 아닙니다.";
        switch (a.Type)
        {
            case "draw":
                if (s.Phase != "draw") return "지금은 뽑을 수 없습니다.";
                var black = a.Flag("black");
                if (s.Pool.All(t => t.Black != black)) return "그 색 타일이 남지 않았습니다.";
                Draw(s, seat, black);
                return null;
            case "guess":
                if (s.Phase is not ("guess" or "more")) return "지금은 추리할 수 없습니다.";
                int target = a.Need("seat"), index = a.Need("index"), number = a.Need("number");
                if (target == seat || target < 0 || target >= s.Players || index < 0 || index >= s.Rows[target].Count) return "상대의 타일을 고르세요.";
                if (number is < -1 or > 11) return "0부터 11, 또는 조커를 고르세요.";
                if (s.Rows[target][index].Open) return "이미 공개된 타일입니다.";
                Guess(s, seat, target, index, number);
                return null;
            case "stop":
                if (s.Phase != "more") return "적어도 한 번은 추리해야 합니다.";
                Next(s);
                return null;
            case "reveal":
                if (s.Phase != "penalty") return "지금은 공개하지 않습니다.";
                var i = a.Need("index");
                if (i < 0 || i >= s.Rows[seat].Count || s.Rows[seat][i].Open) return "숨겨진 내 타일을 고르세요.";
                Open(s, seat, i);
                if (s.Result is null) Next(s);
                return null;
            default: return "알 수 없는 행동입니다.";
        }
    }

    private static void PlaceJoker(SecretCodeState s, int seat, int at)
    {
        s.Rows[seat].Insert(at, s.Loose[seat].Pop());
        if (s.Phase == "place") { s.Fresh = at; s.Phase = "guess"; }
        else if (s.Loose.All(l => l.Count == 0)) s.Phase = "draw";
    }

    private static void Draw(SecretCodeState s, int seat, bool black)
    {
        var at = s.Pool.FindLastIndex(t => t.Black == black);
        var tile = s.Pool[at];
        s.Pool.RemoveAt(at);
        s.Say($"{s.Names[seat]} — {(black ? "검은" : "흰")} 타일 뽑기");
        if (tile.Number < 0) { s.Loose[seat].Add(tile); s.Phase = "place"; return; }
        s.Fresh = Insert(s.Rows[seat], tile);
        s.Phase = "guess";
    }

    private static void Guess(SecretCodeState s, int seat, int target, int index, int number)
    {
        var hit = s.Rows[target][index].Number == number;
        s.LastGuess = [seat, target, index, number, hit ? 1 : 0];
        s.Say($"{s.Names[seat]}: {s.Names[target]}의 {index + 1}번째는 {(number < 0 ? "조커" : number)}? — {(hit ? "정답!" : "땡")}");
        if (hit)
        {
            Open(s, target, index);
            if (s.Result is null) s.Phase = "more";
        }
        else if (s.Fresh >= 0)
        {
            Open(s, seat, s.Fresh);
            if (s.Result is null) Next(s);
        }
        else
        {
            s.Phase = "penalty";
        }
    }

    private static void Open(SecretCodeState s, int seat, int index)
    {
        s.Rows[seat][index].Open = true;
        if (Alive(s, seat)) return;
        s.OutOrder.Add(seat);
        s.Say($"{s.Names[seat]} 탈락 — 코드가 모두 밝혀졌습니다.");
        var alive = Enumerable.Range(0, s.Players).Where(i => Alive(s, i)).ToList();
        if (alive.Count > 1) return;
        var scores = new int[s.Players];
        for (var i = 0; i < s.OutOrder.Count; i++) scores[s.OutOrder[i]] = i;
        scores[alive[0]] = s.Players - 1;
        s.Finish(scores, [alive[0]]);
    }

    private static void Next(SecretCodeState s)
    {
        do s.Turn = (s.Turn + 1) % s.Players; while (!Alive(s, s.Turn));
        s.Fresh = -1;
        s.Phase = s.Pool.Count > 0 ? "draw" : "guess";
    }

    protected override void Auto(SecretCodeState s, int seat, GameContext ctx)
    {
        switch (s.Phase)
        {
            case "setup" or "place": PlaceJoker(s, seat, ctx.Rng.Next(s.Rows[seat].Count + 1)); break;
            case "draw": Draw(s, seat, ctx.Rng.Pick(s.Pool).Black); break;
            case "more": Next(s); break;
            case "penalty":
                Open(s, seat, ctx.Rng.Pick(Enumerable.Range(0, s.Rows[seat].Count).Where(i => !s.Rows[seat][i].Open).ToList()));
                if (s.Result is null) Next(s);
                break;
            default:
                var hidden = Enumerable.Range(0, s.Players).Where(p => p != seat)
                    .SelectMany(p => Enumerable.Range(0, s.Rows[p].Count).Where(i => !s.Rows[p][i].Open).Select(i => (p, i))).ToList();
                var (target, index) = ctx.Rng.Pick(hidden);
                Guess(s, seat, target, index, ctx.Rng.Pick(Candidates(s, seat, target, index)));
                break;
        }
    }

    /// <summary>공개된 타일과 내 타일로 좁힌 후보 (자동 진행용 — 조커는 다른 후보가 없을 때만).</summary>
    private static List<int> Candidates(SecretCodeState s, int seat, int target, int index)
    {
        var row = s.Rows[target];
        var black = row[index].Black;
        var known = s.Rows.SelectMany((r, p) => r.Where(t => t.Open || p == seat)).Where(t => t.Black == black).Select(t => t.Number).ToHashSet();
        var low = row.Take(index).Where(t => t.Open && t.Number >= 0).Select(t => t.Number).DefaultIfEmpty(0).Max();
        var high = row.Skip(index + 1).Where(t => t.Open && t.Number >= 0).Select(t => t.Number).DefaultIfEmpty(11).Min();
        var list = Enumerable.Range(low, Math.Max(0, high - low + 1)).Where(n => !known.Contains(n)).ToList();
        if (!known.Contains(-1)) list.Add(-1);
        return list.Count > 0 ? list : [-1];
    }

    protected override object Show(SecretCodeState s, int seat) => new
    {
        rows = s.Rows.Select((row, p) => row.Select((t, i) => new
        {
            black = t.Black,
            open = t.Open,
            number = t.Open || p == seat || s.Result is not null ? t.Number : (int?)null,
            fresh = p == s.Turn && i == s.Fresh,
        })),
        loose = seat < 0 ? [] : s.Loose[seat].Select(t => t.Black),
        looseCounts = s.Loose.Select(l => l.Count),
        poolBlack = s.Pool.Count(t => t.Black),
        poolWhite = s.Pool.Count(t => !t.Black),
        turn = s.Turn,
        phase = s.Phase,
        lastGuess = s.LastGuess,
    };
}
