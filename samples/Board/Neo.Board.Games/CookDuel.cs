using Neo.Core.Localization;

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
/// 재료 · 섞는 법 · 대전의 값은 화면과 같은 rules.json 을, 문구는 cook.ko.json 을 읽는다. 꺼내기 · 합치기 · 내기는 모두 여기서 판정한다.
/// </summary>
public sealed class CookDuel : BoardGame<CookDuelState>
{
    public const string Id = "cook-duel";
    public const int MadeId = 1_000_000;

    // 판의 크기와 단계는 규칙이라 화면(game.ts)과 여기에 정해 둔다. 같은지는 cook-moves.json 을 다시 두어 확인한다
    private const int Columns = 7;
    private const int Rows = 7;
    private const int TopLevel = 6;
    private const int FirstDish = 4;
    private const int Guests = 6;

    internal static CookRules Rules => BoardRules.Current.Cook;
    private static readonly Derived<Dictionary<string, string>> MixesNow = new(() => Rules.Mixes
        .SelectMany(m => new[] { (Pair: $"{m.Value[0]}+{m.Value[1]}", m.Key), (Pair: $"{m.Value[1]}+{m.Value[0]}", m.Key) }).ToDictionary(p => p.Pair, p => p.Key));
    private static Dictionary<string, string> MixOf => MixesNow.Value;

    /// <summary>요리마다 들어간 1단계 재료의 수.</summary>
    private static readonly Derived<IReadOnlyDictionary<string, int>> DishesNow = new(() => Rules.Chains
        .SelectMany(c => Enumerable.Range(FirstDish, TopLevel - FirstDish + 1).Select(level => c + level)).Concat(Rules.Mixes.Keys.Select(m => m + 1)).ToDictionary(key => key, Worth));
    internal static IReadOnlyDictionary<string, int> Dishes => DishesNow.Value;

    static CookDuel() => NeoText.AddEmbedded(typeof(CookDuel).Assembly);

    public static int CountdownMs => Rules.Duel.CountdownSeconds * 1000;

    /// <summary>끊긴 것으로 본 뒤(서버 설정 AwayAfterSeconds) 더 기다리는 시간.</summary>
    public static int GoneMs => Rules.Duel.GoneSeconds * 1000;

    private static int Worth(string key)
        => Rules.Mixes.TryGetValue(key[..^1], out var of) ? Worth(of[0]) + Worth(of[1]) + Rules.Coins.MixBonus : 1 << (key[^1] - '1');

    public override GameInfo Info => new(Id, NeoText.Get("cook_duel.name"), NeoText.Get("cook_duel.summary", Rules.Duel.Goal), 2, 2, true);

    /// <summary>한 판의 제한 시간. 다 되면 점수가 높은 쪽이 이긴다.</summary>
    protected override int TurnSeconds => Rules.Duel.LimitSeconds;

    protected override IReadOnlyList<int> Turn(CookDuelState s) => [];

    protected override void Setup(CookDuelState s, GameContext ctx)
    {
        s.Boards = [.. s.Names.Select(_ => NewBoard())];
        s.Scores = new int[s.Players];
        s.Pulled = [.. s.Names.Select(_ => Rules.Tools.Keys.ToDictionary(t => t, _ => 0))];
        s.Luck = Rules.Tools.Keys.ToDictionary(t => t, _ => new List<int>());
        s.Made = new int[s.Players];
        s.Acked = new int[s.Players];
        s.LastPull = new int[s.Players];
        s.LoseAt = new long[s.Players];
        s.StartsAt = ctx.Now + CountdownMs;
        while (s.Orders.Count < Rules.Duel.OrderSlots) s.Orders.Add(NextOrder(s, ctx));
    }

    /// <summary>도구를 하나씩, 판의 왼쪽과 오른쪽에 한 줄 걸러 놓는다.</summary>
    private static CookItem?[] NewBoard()
    {
        var cells = new CookItem?[Columns * Rows];
        foreach (var (tool, i) in Rules.Tools.Keys.Select((t, i) => (t, i)))
            cells[(1 + i / 2 * 2) * Columns + (i % 2 == 0 ? 1 : Columns - 2)] = new CookItem(-1 - i, tool, 1);
        return cells;
    }

    /// <summary>점수가 오를수록 손이 더 가는 요리. 지금 주문과 겹치거나 누가 이미 만들어 둔 것은 시키지 않는다.</summary>
    private static CookOrder NextOrder(CookDuelState s, GameContext ctx)
    {
        var limit = Rules.Duel.OrderWorth.Last(step => step.From <= s.Scores.Sum()).Max;
        var taken = s.Orders.Append(s.LastOrder).SelectMany(o => o?.Wants ?? []).Concat(s.Boards.SelectMany(b => b).Select(c => c?.Key)).ToHashSet();
        var all = Dishes.Where(d => d.Value >= Rules.Duel.MinWorth && d.Value <= limit).Select(d => d.Key).ToList();
        var fresh = all.Where(d => !taken.Contains(d)).ToList();
        var guests = Enumerable.Range(0, Guests).Except(s.Orders.Append(s.LastOrder).Select(o => o?.Guest ?? -1)).ToList();
        return new CookOrder(++s.Ordered, ctx.Rng.Pick(guests), [ctx.Rng.Pick(fresh.Count > 0 ? fresh : all)]);
    }

    protected override string? Play(CookDuelState s, int seat, GameAction a, GameContext ctx)
    {
        if (ctx.Now < s.StartsAt) return NeoText.Get("cook_duel.not_started");
        var cells = s.Boards[seat];
        var error = a.Type switch
        {
            "pull" => Pull(s, seat, cells, Cell(a, "at"), ctx),
            "drop" => Drop(s, seat, cells, a),
            "arrange" => Arrange(cells, a.Ints("layout")),
            "clear" => Clear(cells, Cell(a, "at"), a.Need("item")),
            "serve" => Serve(s, seat, cells, a.Need("order"), ctx),
            _ => NeoText.Get("cook_duel.unknown_action"),
        };
        if (error is null) s.Acked[seat] = a.Int("n") ?? s.Acked[seat];
        return error;
    }

    private static int Cell(GameAction a, string name)
        => a.Need(name) is var at && at >= 0 && at < Columns * Rows ? at : throw new BadActionException(name);

    private static string? Pull(CookDuelState s, int seat, CookItem?[] cells, int at, GameContext ctx)
    {
        if (cells[at] is not { } tool || !Rules.Tools.TryGetValue(tool.Kind, out var gives)) return NeoText.Get("cook_duel.not_tool");
        var to = NearestEmpty(cells, at);
        if (to < 0) return NeoText.Get("cook_duel.full");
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
        if (from == to || cells[from] is not { } item || item.Id != a.Need("item") || (cells[to]?.Id ?? 0) != a.Need("onto")) return NeoText.Get("cook_duel.changed");
        if (Drop(cells, from, to, MadeId + s.Made[seat])) s.Made[seat]++;
        return null;
    }

    /// <summary>끌어다 놓기: 섞이면 섞고, 같은 것이면 합치고, 아니면 자리를 바꾼다. 새것이 생겼으면 true.</summary>
    internal static bool Drop(CookItem?[] cells, int from, int to, int id)
    {
        var (a, b) = (cells[from]!, cells[to]);
        var made = b is null ? null
            : MixOf.TryGetValue($"{a.Key}+{b.Key}", out var mix) ? new CookItem(id, mix, 1)
            : a.Key == b.Key && !Rules.Mixes.ContainsKey(a.Kind) && !Rules.Tools.ContainsKey(a.Kind) && a.Level < TopLevel ? new CookItem(id, a.Kind, a.Level + 1)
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
            var (x, y) = (at % Columns - from % Columns, at / Columns - from / Columns);
            if (x * x + y * y >= least) continue;
            (best, least) = (at, x * x + y * y);
        }

        return best;
    }

    /// <summary>칸마다 놓을 것의 번호대로 다시 놓는다 (정렬과 되돌리기). 판에 없는 번호는 건너뛰고, 자리를 받지 못한 것은 앞의 빈 칸부터 채운다 — 그사이 나온 재료가 사라지지 않게.</summary>
    private static string? Arrange(CookItem?[] cells, int[] layout)
    {
        if (layout.Length != cells.Length) return NeoText.Get("cook_duel.wrong_size");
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
        if (cells[at] is not { } item || item.Id != id) return NeoText.Get("cook_duel.changed");
        if (Rules.Tools.ContainsKey(item.Kind)) return NeoText.Get("cook_duel.keep_tool");
        cells[at] = null;
        return null;
    }

    private static string? Serve(CookDuelState s, int seat, CookItem?[] cells, int orderId, GameContext ctx)
    {
        var slot = s.Orders.FindIndex(o => o.Id == orderId);
        if (slot < 0) return NeoText.Get("cook_duel.too_late");
        var order = s.Orders[slot];
        var left = cells.ToArray();
        foreach (var want in order.Wants)
        {
            var at = Array.FindIndex(left, c => c?.Key == want);
            if (at < 0) return NeoText.Get("cook_duel.not_made");
            left[at] = null;
        }

        left.CopyTo(cells, 0);
        (s.LastSeat, s.LastOrder) = (seat, order);
        if (++s.Scores[seat] >= Rules.Duel.Goal) { End(s, "goal", [seat]); return null; }
        s.Orders[slot] = NextOrder(s, ctx);
        return null;
    }

    private static void End(CookDuelState s, string ending, int[] winners)
    {
        s.Ending = ending;
        s.Finish(s.Scores, winners);
    }

    protected override void LeaveCore(CookDuelState s, int seat, GameContext ctx)
    {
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
        goal = Rules.Duel.Goal,
        orders = s.Orders,
        startsAt = s.StartsAt,
        loseAt = s.LoseAt,
        lastSeat = s.LastSeat,
        lastOrder = s.LastOrder,
        ending = s.Ending,
    };
}
