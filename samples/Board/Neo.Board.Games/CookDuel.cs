using System.Text.Json;

namespace Neo.Board.Games;

/// <summary>판에 놓인 것 하나. 꺼낸 것은 1부터, 합쳐 만든 것은 <see cref="CookDuel.MadeId"/> 부터 번호를 준다 — 화면이 답을 기다리지 않고 같은 번호로 먼저 그릴 수 있다.</summary>
public sealed record CookItem(int Id, string Kind, int Level)
{
    internal string Key => Kind + Level;
}

/// <summary>두 사람이 함께 보는 주문. 먼저 낸 사람이 점수를 얻는다.</summary>
public sealed record CookOrder(int Id, int Guest, string[] Wants);

public sealed class CookDuelState : GameState
{
    /// <summary>자리마다 7×7 칸.</summary>
    public CookItem?[][] Boards = [];
    public int[] Scores = [];
    public List<CookOrder> Orders = [];
    public int Ordered;

    /// <summary>도구마다 나올 재료의 차례 (0 · 1). 두 사람에게 같은 차례로 나와 운의 차이가 없다.</summary>
    public Dictionary<string, List<int>> Luck = [];
    public Dictionary<string, int>[] Pulled = [];
    public int[] Made = [];

    /// <summary>자리마다 처리한 마지막 행동 번호.</summary>
    public int[] Acked = [];
    public int[] LastPull = [];

    public long StartsAt;

    /// <summary>오래 끊긴 자리가 이 시각까지 안 오면 진다 (0 = 해당 없음).</summary>
    public long[] LoseAt = [];

    /// <summary>방금 낸 사람과 주문.</summary>
    public int LastSeat = -1;
    public CookOrder? LastOrder;

    /// <summary>goal · time · left · gone</summary>
    public string? Ending;
}

/// <summary>
/// 요리 대전 (화면은 clients/apps/cook-web): 같은 새 판에서 같은 주문을 두고 먼저 만들어 낸 사람이 1점, 먼저 5점이면 이긴다.
/// 재료와 섞는 법은 화면의 규칙(game.ts)에서 뽑은 cook.json 을 읽고, 꺼내기 · 합치기 · 내기는 모두 여기서 판정한다.
/// </summary>
public sealed class CookDuel : BoardGame<CookDuelState>
{
    public const string Id = "cook-duel";
    public const int Goal = 5;
    public const int OrderSlots = 2;
    public const int MadeId = 1_000_000;
    public const int CountdownMs = 5000;

    /// <summary>끊긴 것으로 본 뒤(서버 설정 AwayAfterSeconds) 더 기다리는 시간.</summary>
    public const int GoneMs = 15_000;

    private sealed record Rules(int Columns, int Rows, int Guests, int TopLevel, Dictionary<string, string[]> Tools, Dictionary<string, string[]> Mixes, Dictionary<string, int> Dishes);

    private static readonly Rules Cook = Read();
    private static readonly Dictionary<string, string> MixOf = Cook.Mixes
        .SelectMany(m => new[] { (Pair: $"{m.Value[0]}+{m.Value[1]}", m.Key), (Pair: $"{m.Value[1]}+{m.Value[0]}", m.Key) }).ToDictionary(p => p.Pair, p => p.Key);

    private static Rules Read()
    {
        using var stream = typeof(CookDuel).Assembly.GetManifestResourceStream("cook.json")!;
        return JsonSerializer.Deserialize<Rules>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    public override GameInfo Info { get; } = new(Id, "요리 대전", "같은 주문을 먼저 만들어 내세요. 먼저 5점!", 2, 2, true);

    /// <summary>한 판의 제한 시간. 다 되면 점수가 높은 쪽이 이긴다.</summary>
    protected override int TurnSeconds => 600;

    protected override IReadOnlyList<int> Turn(CookDuelState s) => [];

    protected override void Setup(CookDuelState s, GameContext ctx)
    {
        s.Boards = [.. s.Names.Select(_ => NewBoard())];
        s.Scores = new int[s.Players];
        s.Pulled = [.. s.Names.Select(_ => Cook.Tools.Keys.ToDictionary(t => t, _ => 0))];
        s.Luck = Cook.Tools.Keys.ToDictionary(t => t, _ => new List<int>());
        s.Made = new int[s.Players];
        s.Acked = new int[s.Players];
        s.LastPull = new int[s.Players];
        s.LoseAt = new long[s.Players];
        s.StartsAt = ctx.Now + CountdownMs;
        while (s.Orders.Count < OrderSlots) s.Orders.Add(NextOrder(s, ctx));
    }

    /// <summary>도구를 하나씩, 판의 왼쪽과 오른쪽에 한 줄 걸러 놓는다.</summary>
    private static CookItem?[] NewBoard()
    {
        var cells = new CookItem?[Cook.Columns * Cook.Rows];
        foreach (var (tool, i) in Cook.Tools.Keys.Select((t, i) => (t, i)))
            cells[(1 + i / 2 * 2) * Cook.Columns + (i % 2 == 0 ? 1 : Cook.Columns - 2)] = new CookItem(-1 - i, tool, 1);
        return cells;
    }

    /// <summary>점수가 오를수록 손이 더 가는 요리. 지금 주문과 겹치거나 누가 이미 만들어 둔 것은 시키지 않는다.</summary>
    private static CookOrder NextOrder(CookDuelState s, GameContext ctx)
    {
        var limit = s.Scores.Sum() switch { < 3 => 8, < 6 => 12, _ => 16 };
        var taken = s.Orders.Append(s.LastOrder).SelectMany(o => o?.Wants ?? []).Concat(s.Boards.SelectMany(b => b).Select(c => c?.Key)).ToHashSet();
        var all = Cook.Dishes.Where(d => d.Value >= 7 && d.Value <= limit).Select(d => d.Key).ToList();
        var fresh = all.Where(d => !taken.Contains(d)).ToList();
        var guests = Enumerable.Range(0, Cook.Guests).Except(s.Orders.Append(s.LastOrder).Select(o => o?.Guest ?? -1)).ToList();
        return new CookOrder(++s.Ordered, ctx.Rng.Pick(guests), [ctx.Rng.Pick(fresh.Count > 0 ? fresh : all)]);
    }

    protected override string? Play(CookDuelState s, int seat, GameAction a, GameContext ctx)
    {
        if (ctx.Now < s.StartsAt) return "아직 시작하지 않았어요.";
        var cells = s.Boards[seat];
        var error = a.Type switch
        {
            "pull" => Pull(s, seat, cells, Cell(a, "at"), ctx),
            "drop" => Drop(s, seat, cells, a),
            "arrange" => Arrange(cells, a.Ints("layout")),
            "clear" => Clear(cells, Cell(a, "at"), a.Need("item")),
            "serve" => Serve(s, seat, cells, a.Need("order"), ctx),
            _ => "알 수 없는 행동입니다.",
        };
        if (error is null) s.Acked[seat] = a.Int("n") ?? s.Acked[seat];
        return error;
    }

    private static int Cell(GameAction a, string name)
        => a.Need(name) is var at && at >= 0 && at < Cook.Columns * Cook.Rows ? at : throw new BadActionException(name);

    private static string? Pull(CookDuelState s, int seat, CookItem?[] cells, int at, GameContext ctx)
    {
        if (cells[at] is not { } tool || !Cook.Tools.TryGetValue(tool.Kind, out var gives)) return "도구가 아니에요.";
        var to = NearestEmpty(cells, at);
        if (to < 0) return "자리가 없어요.";
        var luck = s.Luck[tool.Kind];
        var turn = s.Pulled[seat][tool.Kind]++;
        if (turn == luck.Count) luck.Add(ctx.Rng.Next(gives.Length));
        cells[to] = new CookItem(s.Pulled[seat].Values.Sum(), gives[luck[turn]], 1);
        s.LastPull[seat] = at;
        return null;
    }

    /// <summary>화면이 본 것과 지금 판이 다르면(그사이 재료가 나와 자리를 차지했다) 받지 않는다.</summary>
    private static string? Drop(CookDuelState s, int seat, CookItem?[] cells, GameAction a)
    {
        var (from, to) = (Cell(a, "from"), Cell(a, "to"));
        if (from == to || cells[from] is not { } item || item.Id != a.Need("item") || (cells[to]?.Id ?? 0) != a.Need("onto")) return "판이 그사이 바뀌었어요.";
        if (Drop(cells, from, to, MadeId + s.Made[seat])) s.Made[seat]++;
        return null;
    }

    /// <summary>끌어다 놓기: 섞이면 섞고, 같은 것이면 합치고, 아니면 자리를 바꾼다. 새것이 생겼으면 true.</summary>
    internal static bool Drop(CookItem?[] cells, int from, int to, int id)
    {
        var (a, b) = (cells[from]!, cells[to]);
        var made = b is null ? null
            : MixOf.TryGetValue($"{a.Key}+{b.Key}", out var mix) ? new CookItem(id, mix, 1)
            : a.Key == b.Key && !Cook.Mixes.ContainsKey(a.Kind) && !Cook.Tools.ContainsKey(a.Kind) && a.Level < Cook.TopLevel ? new CookItem(id, a.Kind, a.Level + 1)
            : null;
        cells[from] = made is null ? b : null;
        cells[to] = made ?? a;
        return made is not null;
    }

    /// <summary>가장 가까운 빈 칸 (같으면 앞 칸). 꽉 찼으면 -1.</summary>
    internal static int NearestEmpty(CookItem?[] cells, int from)
    {
        var (best, least) = (-1, int.MaxValue);
        for (var at = 0; at < cells.Length; at++)
        {
            if (cells[at] is not null) continue;
            var (x, y) = (at % Cook.Columns - from % Cook.Columns, at / Cook.Columns - from / Cook.Columns);
            if (x * x + y * y >= least) continue;
            (best, least) = (at, x * x + y * y);
        }

        return best;
    }

    /// <summary>칸마다 놓을 것의 번호대로 다시 놓는다 (정렬과 되돌리기). 판에 없는 번호는 건너뛰고, 자리를 받지 못한 것은 앞의 빈 칸부터 채운다 — 그사이 나온 재료가 사라지지 않게.</summary>
    private static string? Arrange(CookItem?[] cells, int[] layout)
    {
        if (layout.Length != cells.Length) return "판의 크기가 달라요.";
        var left = cells.OfType<CookItem>().ToList();
        for (var at = 0; at < cells.Length; at++)
        {
            cells[at] = left.Find(c => c.Id == layout[at]);
            if (cells[at] is { } item) left.Remove(item);
        }

        foreach (var item in left) cells[Array.IndexOf(cells, null)] = item;
        return null;
    }

    private static string? Clear(CookItem?[] cells, int at, int id)
    {
        if (cells[at] is not { } item || item.Id != id) return "판이 그사이 바뀌었어요.";
        if (Cook.Tools.ContainsKey(item.Kind)) return "도구는 치울 수 없어요.";
        cells[at] = null;
        return null;
    }

    private static string? Serve(CookDuelState s, int seat, CookItem?[] cells, int orderId, GameContext ctx)
    {
        var slot = s.Orders.FindIndex(o => o.Id == orderId);
        if (slot < 0) return "한발 늦었어요!";
        var order = s.Orders[slot];
        var left = cells.ToArray();
        foreach (var want in order.Wants)
        {
            var at = Array.FindIndex(left, c => c?.Key == want);
            if (at < 0) return "아직 다 만들지 않았어요.";
            left[at] = null;
        }

        left.CopyTo(cells, 0);
        (s.LastSeat, s.LastOrder) = (seat, order);
        if (++s.Scores[seat] >= Goal) { End(s, "goal", [seat]); return null; }
        s.Orders[slot] = NextOrder(s, ctx);
        return null;
    }

    private static void End(CookDuelState s, string ending, int[] winners)
    {
        s.Ending = ending;
        s.Finish(s.Scores, winners);
    }

    public override void Leave(GameState state, int seat, GameContext ctx)
    {
        var s = (CookDuelState)state;
        if (s.Result is null) End(s, "left", [1 - seat]);
    }

    /// <summary>컴퓨터가 대신 두지 않는다. 오래 끊기면 지고, 시간이 다 되면 점수로 가린다.</summary>
    protected override void Auto(CookDuelState s, int seat, GameContext ctx) { }

    protected override void TickCore(CookDuelState s, GameContext ctx)
    {
        var changed = false;
        for (var i = 0; i < s.Players; i++)
        {
            if (s.Away[i] == s.LoseAt[i] > 0) continue;
            s.LoseAt[i] = s.Away[i] ? ctx.Now + GoneMs : 0;
            changed = true;
        }

        if (Enumerable.Range(0, s.Players).Where(i => s.LoseAt[i] > 0).OrderBy(i => s.LoseAt[i]).FirstOrDefault(-1) is >= 0 and var gone && ctx.Now >= s.LoseAt[gone])
        {
            End(s, "gone", [1 - gone]);
            changed = true;
        }
        else if (ctx.Now >= s.Deadline)
        {
            s.Ending = "time";
            s.FinishByScore(s.Scores);
            changed = true;
        }

        if (changed) Changed(s, ctx);
    }

    protected override long? NextTickCore(CookDuelState s)
        => Enumerable.Range(0, s.Players).Select(i => s.Away[i] != s.LoseAt[i] > 0 ? s.ChangedAt : s.LoseAt[i] > 0 ? s.LoseAt[i] : long.MaxValue).Append(s.Deadline!.Value).Min();

    protected override void Changed(CookDuelState s, GameContext ctx)
    {
        var deadline = s.Deadline;
        base.Changed(s, ctx);
        if (s.Result is null) s.Deadline = deadline ?? s.Deadline + CountdownMs;   // 한 판의 시간은 한 번만 정한다
    }

    protected override object Show(CookDuelState s, int seat) => new
    {
        cells = s.Boards[Math.Max(0, seat)],
        rival = s.Boards[seat == 0 ? 1 : 0].Select(c => c?.Key ?? ""),
        made = s.Made[Math.Max(0, seat)],
        acked = s.Acked[Math.Max(0, seat)],
        lastPull = s.LastPull[Math.Max(0, seat)],
        scores = s.Scores,
        goal = Goal,
        orders = s.Orders,
        startsAt = s.StartsAt,
        loseAt = s.LoseAt,
        lastSeat = s.LastSeat,
        lastOrder = s.LastOrder,
        ending = s.Ending,
    };
}
