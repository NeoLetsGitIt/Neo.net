namespace Neo.Board.Games;

public sealed class IslandVillageState : GameState
{
    /// <summary>땅 19곳의 자원(-1 은 모래밭)과 숫자, 너구리가 있는 땅.</summary>
    public int[] Land = [];
    public int[] Number = [];
    public int Raccoon;

    /// <summary>항구마다 바꿔 주는 자원 (-1 은 아무거나 셋에 하나).</summary>
    public int[] Ports = [];

    /// <summary>모퉁이 54곳의 주인(없으면 -1)과 크기(1 마을 · 2 읍내), 변 72곳의 길 주인.</summary>
    public int[] Owner = [];
    public int[] Size = [];
    public int[] Roads = [];

    /// <summary>자리마다 자원 다섯: 나무 · 벽돌 · 양털 · 밀 · 돌.</summary>
    public int[][] Hands = [];
    public int[] Bank = [];

    /// <summary>자리마다 가진 카드와, 그중 이번 차례에 사서 아직 못 쓰는 카드.</summary>
    public List<string>[] Cards = [];
    public List<string> Bought = [];
    public List<string> Deck = [];
    public bool Played;
    public int[] Guards = [];

    public int Turn;
    public int Round = 1;

    /// <summary>village · path (처음 놓기) · roll · discard · raccoon · main.</summary>
    public string Phase = "village";

    /// <summary>처음 놓기의 몇 번째인지, 방금 놓은 마을.</summary>
    public int Placed;
    public int LastVillage = -1;

    public int[] Dice = [];
    public int Rolls;
    public bool Rolled;
    public int[] Discard = [];
    public int FreeRoads;
    public int Longest = -1;
    public int Largest = -1;

    /// <summary>차례인 사람이 내건 교환: 줄 것과 받을 것, 아직 답하지 않은 자리들.</summary>
    public int[]? Give;
    public int[]? Get;
    public List<int> Asked = [];

    /// <summary>방금 생긴 자원: 자리 · 자원 · 개수.</summary>
    public List<int[]> Gains = [];
}

/// <summary>육각 땅 19곳의 모퉁이와 변. 좌표는 화면이 그대로 쓴다 (땅 한 변이 100).</summary>
public static class IslandMap
{
    public static readonly int[][] Centers;

    /// <summary>모퉁이의 좌표, 변의 두 모퉁이, 땅마다 둘러싼 모퉁이 여섯.</summary>
    public static readonly int[][] Corners;
    public static readonly int[][] Edges;
    public static readonly int[][] Around;

    /// <summary>모퉁이마다 이어진 변과 이웃 모퉁이.</summary>
    public static readonly int[][] EdgesAt;
    public static readonly int[][] Near;

    /// <summary>항구가 있는 바닷가 변 아홉.</summary>
    public static readonly int[] PortEdges;

    static IslandMap()
    {
        var centers = new List<int[]>();
        var corners = new List<int[]>();
        var around = new List<int[]>();
        var edges = new List<int[]>();
        var beside = new List<int>();   // 변마다 닿은 땅의 수
        var half = Math.Sqrt(3) / 2 * 100;
        for (var r = -2; r <= 2; r++)
        {
            for (var q = Math.Max(-2, -2 - r); q <= Math.Min(2, 2 - r); q++)
            {
                var (x, y) = (half * (2 * q + r), 150.0 * r);
                centers.Add([(int)Math.Round(x), (int)y]);
                var six = new int[6];
                for (var k = 0; k < 6; k++)
                {
                    var angle = Math.PI / 3 * k - Math.PI / 2;
                    var (cx, cy) = (x + 100 * Math.Cos(angle), y + 100 * Math.Sin(angle));
                    six[k] = corners.FindIndex(c => Math.Abs(c[0] - cx) < 3 && Math.Abs(c[1] - cy) < 3);
                    if (six[k] >= 0) continue;
                    six[k] = corners.Count;
                    corners.Add([(int)Math.Round(cx), (int)Math.Round(cy)]);
                }

                around.Add(six);
                for (var k = 0; k < 6; k++)
                {
                    var (a, b) = (Math.Min(six[k], six[(k + 1) % 6]), Math.Max(six[k], six[(k + 1) % 6]));
                    var at = edges.FindIndex(e => e[0] == a && e[1] == b);
                    if (at >= 0) { beside[at]++; continue; }
                    edges.Add([a, b]);
                    beside.Add(1);
                }
            }
        }

        (Centers, Corners, Around, Edges) = ([.. centers], [.. corners], [.. around], [.. edges]);
        EdgesAt = [.. corners.Select((_, c) => Enumerable.Range(0, edges.Count).Where(e => edges[e].Contains(c)).ToArray())];
        Near = [.. corners.Select((_, c) => EdgesAt[c].Select(e => edges[e][0] == c ? edges[e][1] : edges[e][0]).ToArray())];
        var shore = Enumerable.Range(0, edges.Count).Where(e => beside[e] == 1)
            .OrderBy(e => Math.Atan2(corners[edges[e][0]][1] + corners[edges[e][1]][1], corners[edges[e][0]][0] + corners[edges[e][1]][0])).ToArray();
        PortEdges = [.. new[] { 0, 3, 6, 10, 13, 16, 20, 23, 26 }.Select(i => shore[i])];
    }
}

/// <summary>섬마을 만들기: 주사위가 부른 땅에서 자원을 얻고, 서로 바꿔 가며 길과 마을을 넓힌다.</summary>
public sealed class IslandVillage : BoardGame<IslandVillageState>
{
    private static readonly IslandVillageRules Rules = BoardRules.Current.IslandVillage;
    private static readonly string[] Names = [BoardText.Get("island_village.wood"), BoardText.Get("island_village.brick"), BoardText.Get("island_village.wool"), BoardText.Get("island_village.wheat"), BoardText.Get("island_village.stone")];

    /// <summary>카드: guard 파수꾼 · treasure 보물 · roads 길 닦기 · harvest 풍년 · gather 몽땅 모으기.</summary>
    private static string About(string card) => BoardText.Get("island_village.about_" + card, card == "guard" ? [Rules.GuardsFrom, Rules.AwardPoints] : []);

    private static readonly Dictionary<string, string> CardNames = new()
    {
        ["guard"] = BoardText.Get("island_village.guard"), ["treasure"] = BoardText.Get("island_village.treasure"), ["roads"] = BoardText.Get("island_village.roads"), ["harvest"] = BoardText.Get("island_village.harvest"), ["gather"] = BoardText.Get("island_village.gather"),
    };

    private static readonly int[] RoadCost = Rules.RoadCost;
    private static readonly int[] VillageCost = Rules.VillageCost;
    private static readonly int[] TownCost = Rules.TownCost;
    private static readonly int[] CardCost = Rules.CardCost;
    private static readonly object Costs = new { road = RoadCost, village = VillageCost, town = TownCost, card = CardCost };

    public override GameInfo Info { get; } = new("island-village", BoardText.Get("island_village.name"), BoardText.Get("island_village.summary", BoardRules.Current.IslandVillage.Goal), 2, 4, false);

    protected override void Setup(IslandVillageState s, GameContext ctx)
    {
        s.Land = [.. ctx.Rng.Shuffled(new[] { 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, -1 })];
        s.Raccoon = Array.IndexOf(s.Land, -1);
        do
        {
            var numbers = ctx.Rng.Shuffled(new[] { 2, 3, 3, 4, 4, 5, 5, 6, 6, 8, 8, 9, 9, 10, 10, 11, 11, 12 });
            s.Number = [.. s.Land.Select(l => l < 0 ? 0 : numbers.Pop())];
        }
        while (Crowded(s));
        s.Ports = [.. ctx.Rng.Shuffled(new[] { -1, -1, -1, -1, 0, 1, 2, 3, 4 })];
        s.Owner = [.. IslandMap.Corners.Select(_ => -1)];
        s.Size = new int[IslandMap.Corners.Length];
        s.Roads = [.. IslandMap.Edges.Select(_ => -1)];
        s.Hands = [.. s.Names.Select(_ => new int[5])];
        s.Bank = [.. Enumerable.Repeat(Rules.Bank, 5)];
        s.Cards = [.. s.Names.Select(_ => new List<string>())];
        s.Deck = ctx.Rng.Shuffled(Rules.Cards.SelectMany(c => Enumerable.Repeat(c.Key, c.Value)));
        s.Guards = new int[s.Players];
        s.Discard = new int[s.Players];
    }

    /// <summary>자주 나오는 6 · 8 이 붙어 있다.</summary>
    private static bool Crowded(IslandVillageState s)
    {
        var hot = Enumerable.Range(0, s.Land.Length).Where(h => s.Number[h] is 6 or 8).ToList();
        return hot.Any(a => hot.Any(b => a < b && IslandMap.Around[a].Intersect(IslandMap.Around[b]).Any()));
    }

    protected override IReadOnlyList<int> Turn(IslandVillageState s)
        => s.Phase == "discard" ? [.. Enumerable.Range(0, s.Players).Where(i => s.Discard[i] > 0)] : s.Give is not null ? s.Asked : [s.Turn];

    protected override void Changed(IslandVillageState s, GameContext ctx)
    {
        base.Changed(s, ctx);
        if (s.Result is null && s.Give is not null) s.Deadline = Math.Min(s.Deadline!.Value, ctx.Now + Rules.OfferSeconds * 1000L);
    }

    // ───────── 놓을 수 있는 자리 ─────────

    private static bool Free(IslandVillageState s, int corner) => s.Owner[corner] < 0 && IslandMap.Near[corner].All(n => s.Owner[n] < 0);

    public static List<int> VillageSpots(IslandVillageState s, int seat)
        => [.. Enumerable.Range(0, s.Owner.Length).Where(c => Free(s, c) && (s.Phase == "village" || IslandMap.EdgesAt[c].Any(e => s.Roads[e] == seat)))];

    public static List<int> RoadSpots(IslandVillageState s, int seat)
        => [.. Enumerable.Range(0, s.Roads.Length).Where(e => s.Roads[e] < 0 && (s.Phase == "path"
            ? IslandMap.Edges[e].Contains(s.LastVillage)
            : IslandMap.Edges[e].Any(c => s.Owner[c] == seat || (s.Owner[c] < 0 && IslandMap.EdgesAt[c].Any(o => s.Roads[o] == seat)))))];

    private static List<int> TownSpots(IslandVillageState s, int seat) => [.. Enumerable.Range(0, s.Owner.Length).Where(c => s.Owner[c] == seat && s.Size[c] == 1)];

    private static bool Has(int[] hand, int[] cost) => hand.Zip(cost).All(p => p.First >= p.Second);

    private static int Built(IslandVillageState s, int seat, int size) => Enumerable.Range(0, s.Owner.Length).Count(c => s.Owner[c] == seat && s.Size[c] == size);

    private static bool CanRoad(IslandVillageState s, int seat)
        => s.Phase == "main" && (s.FreeRoads > 0 || Has(s.Hands[seat], RoadCost)) && s.Roads.Count(r => r == seat) < Rules.Roads && RoadSpots(s, seat).Count > 0;

    private static bool CanVillage(IslandVillageState s, int seat)
        => s.Phase == "main" && Has(s.Hands[seat], VillageCost) && Built(s, seat, 1) < Rules.Villages && VillageSpots(s, seat).Count > 0;

    private static bool CanTown(IslandVillageState s, int seat)
        => s.Phase == "main" && Has(s.Hands[seat], TownCost) && Built(s, seat, 2) < Rules.Towns && Built(s, seat, 1) > 0;

    private static bool CanCard(IslandVillageState s, int seat) => s.Phase == "main" && Has(s.Hands[seat], CardCost) && s.Deck.Count > 0;

    /// <summary>은행에서 하나를 받으려면 내야 하는 수 (자원마다).</summary>
    public static int[] Rates(IslandVillageState s, int seat)
    {
        var ports = Enumerable.Range(0, s.Ports.Length).Where(p => IslandMap.Edges[IslandMap.PortEdges[p]].Any(c => s.Owner[c] == seat)).Select(p => s.Ports[p]).ToList();
        return [.. Enumerable.Range(0, 5).Select(r => ports.Contains(r) ? 2 : ports.Contains(-1) ? 3 : 4)];
    }

    /// <summary>너구리를 옮겼을 때 하나 빼앗을 수 있는 자리들.</summary>
    private static List<int> Victims(IslandVillageState s, int seat, int land)
        => [.. IslandMap.Around[land].Select(c => s.Owner[c]).Where(o => o >= 0 && o != seat && s.Hands[o].Sum() > 0).Distinct()];

    // ───────── 행동 ─────────

    protected override string? Play(IslandVillageState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Phase == "discard") return a.Type == "discard" ? Drop(s, seat, a.Ints("cards")) : BoardText.Get("island_village.discarding");
        if (a.Type == "answer")
        {
            if (!s.Asked.Contains(seat)) return BoardText.Get("island_village.no_offer");
            if (a.Flag("yes") && !Has(s.Hands[seat], s.Get!)) return BoardText.Get("island_village.cannot_give");
            Answer(s, seat, a.Flag("yes"));
            return null;
        }

        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        if (a.Type == "cancel")
        {
            if (s.Give is null) return BoardText.Get("island_village.no_own_offer");
            Withdraw(s);
            return null;
        }

        if (s.Give is not null) return BoardText.Get("island_village.withdraw_first");
        switch (s.Phase, a.Type)
        {
            case ("village" or "main", "village"):
                var corner = a.Need("at");
                if (s.Phase == "main" && !CanVillage(s, seat)) return BoardText.Get("island_village.cannot_village");
                if (!VillageSpots(s, seat).Contains(corner)) return BoardText.Get("island_village.village_distance");
                BuildVillage(s, seat, corner);
                return null;
            case ("path" or "main", "road"):
                var edge = a.Need("at");
                if (s.Phase == "main" && !CanRoad(s, seat)) return BoardText.Get("island_village.cannot_road");
                if (!RoadSpots(s, seat).Contains(edge)) return BoardText.Get("island_village.road_connect");
                BuildRoad(s, seat, edge);
                return null;
            case ("main", "town"):
                if (!CanTown(s, seat)) return BoardText.Get("island_village.cannot_town");
                var village = a.Need("at");
                if (!TownSpots(s, seat).Contains(village)) return BoardText.Get("island_village.choose_village");
                Pay(s, seat, TownCost);
                s.Size[village] = 2;
                s.Say(BoardText.Get("island_village.became_town", s.Names[seat]));
                Check(s);
                return null;
            case ("main", "card"):
                if (!CanCard(s, seat)) return BoardText.Get("island_village.cannot_card");
                BuyCard(s, seat);
                return null;
            case ("roll" or "main", "play"):
                return PlayCard(s, seat, a.Text("card") ?? "", a);
            case ("roll", "roll"):
                Roll(s, ctx);
                return null;
            case ("raccoon", "raccoon"):
                var land = a.Need("land");
                if (land < 0 || land >= s.Land.Length || land == s.Raccoon) return BoardText.Get("island_village.choose_other_land");
                var victims = Victims(s, seat, land);
                var from = a.Int("from") ?? (victims.Count == 1 ? victims[0] : -1);
                if (victims.Count > 0 && !victims.Contains(from)) return BoardText.Get("island_village.choose_victim");
                Raid(s, seat, land, victims.Count > 0 ? from : -1, ctx);
                return null;
            case ("main", "bank"):
                var (give, get) = (a.Need("give"), a.Need("get"));
                if (give is < 0 or > 4 || get is < 0 or > 4 || give == get) return BoardText.Get("island_village.choose_trade");
                var rate = Rates(s, seat)[give];
                if (s.Hands[seat][give] < rate) return BoardText.Get("island_village.needs_goods", Names[give], rate);
                if (s.Bank[get] == 0) return BoardText.Get("island_village.bank_empty");
                Move(s, seat, give, -rate);
                Move(s, seat, get, 1);
                s.Say(BoardText.Get("island_village.bank_traded", s.Names[seat], Names[give], rate, Names[get]));
                return null;
            case ("main", "offer"):
                var (offered, wanted) = (a.Ints("give"), a.Ints("get"));
                if (offered.Length != 5 || wanted.Length != 5 || offered.Concat(wanted).Any(n => n < 0 || n > Rules.Bank)) return BoardText.Get("island_village.choose_trade");
                if (offered.Sum() == 0 || wanted.Sum() == 0 || offered.Zip(wanted).Any(p => p.First > 0 && p.Second > 0)) return BoardText.Get("island_village.choose_both");
                if (!Has(s.Hands[seat], offered)) return BoardText.Get("island_village.too_few_goods");
                (s.Give, s.Get) = (offered, wanted);
                s.Asked = [.. Enumerable.Range(0, s.Players).Where(i => i != seat)];
                s.Say(BoardText.Get("island_village.offered", s.Names[seat], List(offered), List(wanted)));
                return null;
            case ("main", "end"):
                Next(s);
                return null;
            default: return BoardText.Get("island_village.not_now");
        }
    }

    private static string List(int[] goods) => string.Join(" · ", goods.Select((n, r) => (n, r)).Where(g => g.n > 0).Select(g => $"{Names[g.r]} {g.n}"));

    /// <summary>은행과 손 사이로 옮긴다 (음수면 은행으로).</summary>
    private static void Move(IslandVillageState s, int seat, int kind, int count)
    {
        s.Hands[seat][kind] += count;
        s.Bank[kind] -= count;
    }

    private static void Pay(IslandVillageState s, int seat, int[] cost)
    {
        for (var r = 0; r < 5; r++) Move(s, seat, r, -cost[r]);
    }

    private void BuildVillage(IslandVillageState s, int seat, int corner)
    {
        (s.Owner[corner], s.Size[corner]) = (seat, 1);
        if (s.Phase == "main")
        {
            Pay(s, seat, VillageCost);
            s.Say(BoardText.Get("island_village.new_village", s.Names[seat]));
            Check(s);
            return;
        }

        // 두 번째 마을은 둘레의 자원을 하나씩 받고 시작한다
        if (s.Placed >= s.Players)
            for (var h = 0; h < s.Land.Length; h++) if (s.Land[h] >= 0 && IslandMap.Around[h].Contains(corner)) Move(s, seat, s.Land[h], 1);
        s.LastVillage = corner;
        s.Phase = "path";
    }

    private void BuildRoad(IslandVillageState s, int seat, int edge)
    {
        s.Roads[edge] = seat;
        if (s.Phase == "main")
        {
            if (s.FreeRoads > 0) s.FreeRoads--;
            else Pay(s, seat, RoadCost);
            if (s.FreeRoads > 0 && !CanRoad(s, seat)) s.FreeRoads = 0;
            Check(s);
            return;
        }

        s.Placed++;
        if (s.Placed == 2 * s.Players)
        {
            s.Phase = "roll";
            s.Say(BoardText.Get("island_village.ready"));
            return;
        }

        // 차례대로 하나씩, 거꾸로 돌아오며 하나씩
        s.Turn = s.Placed < s.Players ? s.Placed : 2 * s.Players - 1 - s.Placed;
        s.Phase = "village";
    }

    private void BuyCard(IslandVillageState s, int seat)
    {
        Pay(s, seat, CardCost);
        var card = s.Deck.Pop();
        s.Cards[seat].Add(card);
        s.Bought.Add(card);
        s.Say(BoardText.Get("island_village.bought_card", s.Names[seat]));
        Check(s);
    }

    private static bool CanPlay(IslandVillageState s, int seat, string card)
        => !s.Played && s.Turn == seat && s.Give is null && card != "treasure" && (s.Phase == "main" || (s.Phase == "roll" && card == "guard"))
           && s.Cards[seat].Count(c => c == card) > s.Bought.Count(c => c == card)
           && (card != "roads" || (s.Roads.Count(r => r == seat) < Rules.Roads && RoadSpots(s, seat).Count > 0));

    private string? PlayCard(IslandVillageState s, int seat, string card, GameAction a)
    {
        if (!CanPlay(s, seat, card)) return BoardText.Get("island_village.card_blocked");
        var said = "";
        switch (card)
        {
            case "guard":
                s.Guards[seat]++;
                s.Phase = "raccoon";
                break;
            case "roads":
                s.FreeRoads = 2;
                break;
            case "harvest":
                var picks = a.Ints("get");
                if (picks.Length != 2 || picks.Any(p => p is < 0 or > 4)) return BoardText.Get("island_village.choose_two");
                if (picks.GroupBy(p => p).Any(g => s.Bank[g.Key] < g.Count())) return BoardText.Get("island_village.bank_too_few");
                foreach (var pick in picks) Move(s, seat, pick, 1);
                said = $": {Names[picks[0]]}, {Names[picks[1]]}";
                break;
            default:
                var kind = a.Need("kind");
                if (kind is < 0 or > 4) return BoardText.Get("island_village.choose_gather");
                var taken = 0;
                for (var other = 0; other < s.Players; other++)
                {
                    if (other == seat) continue;
                    taken += s.Hands[other][kind];
                    s.Hands[other][kind] = 0;
                }

                s.Hands[seat][kind] += taken;
                said = BoardText.Get("island_village.gather_result", Names[kind], taken);
                break;
        }

        s.Played = true;
        s.Cards[seat].Remove(card);
        s.Say($"{s.Names[seat]} — {CardNames[card]}{said}");
        Check(s);
        return null;
    }

    private void Roll(IslandVillageState s, GameContext ctx)
    {
        s.Dice = [ctx.Rng.Next(1, 7), ctx.Rng.Next(1, 7)];
        s.Rolls++;
        s.Rolled = true;
        s.Gains = [];
        var sum = s.Dice.Sum();
        if (sum == 7)
        {
            s.Say(BoardText.Get("island_village.seven", s.Names[s.Turn]));
            for (var i = 0; i < s.Players; i++) s.Discard[i] = s.Hands[i].Sum() > Rules.MostHand ? s.Hands[i].Sum() / 2 : 0;
            s.Phase = s.Discard.Any(d => d > 0) ? "discard" : "raccoon";
            return;
        }

        var due = s.Names.Select(_ => new int[5]).ToArray();
        for (var h = 0; h < s.Land.Length; h++)
        {
            if (s.Number[h] != sum || h == s.Raccoon) continue;
            foreach (var c in IslandMap.Around[h]) if (s.Owner[c] >= 0) due[s.Owner[c]][s.Land[h]] += s.Size[c];
        }

        for (var r = 0; r < 5; r++)
        {
            // 은행에 모자라면 아무도 받지 못한다. 받을 사람이 하나뿐이면 남은 만큼 받는다
            if (due.Sum(d => d[r]) > s.Bank[r] && due.Count(d => d[r] > 0) > 1) continue;
            for (var i = 0; i < s.Players; i++)
            {
                var count = Math.Min(due[i][r], s.Bank[r]);
                if (count == 0) continue;
                Move(s, i, r, count);
                s.Gains.Add([i, r, count]);
            }
        }

        s.Say($"{s.Names[s.Turn]} — {sum}{(s.Gains.Count == 0 ? BoardText.Get("island_village.gather_none") : "")}");
        s.Phase = "main";
    }

    private static string? Drop(IslandVillageState s, int seat, int[] cards)
    {
        if (s.Discard[seat] == 0) return BoardText.Get("island_village.nothing_to_discard");
        if (cards.Length != 5 || cards.Any(c => c < 0) || cards.Sum() != s.Discard[seat]) return BoardText.Get("island_village.choose_count", s.Discard[seat]);
        if (!Has(s.Hands[seat], cards)) return BoardText.Get("island_village.too_few_goods");
        Pay(s, seat, cards);
        s.Discard[seat] = 0;
        s.Say(BoardText.Get("island_village.discarded", s.Names[seat], cards.Sum()));
        if (s.Discard.All(d => d == 0)) s.Phase = "raccoon";
        return null;
    }

    private void Raid(IslandVillageState s, int seat, int land, int from, GameContext ctx)
    {
        s.Raccoon = land;
        s.Phase = s.Rolled ? "main" : "roll";   // 굴리기 전에 파수꾼을 썼으면 이제 굴린다
        if (from >= 0)
        {
            var kind = ctx.Rng.Pick(Enumerable.Range(0, 5).SelectMany(r => Enumerable.Repeat(r, s.Hands[from][r])).ToList());
            s.Hands[from][kind]--;
            s.Hands[seat][kind]++;
        }

        s.Say(BoardText.Get("island_village.raccoon_moved", s.Names[seat], from >= 0 ? BoardText.Get("island_village.stole", s.Names[from]) : ""));
        Check(s);
    }

    private static void Withdraw(IslandVillageState s)
    {
        (s.Give, s.Get) = (null, null);
        s.Asked = [];
    }

    private static void Answer(IslandVillageState s, int seat, bool yes)
    {
        s.Asked.Remove(seat);
        if (yes)
        {
            for (var r = 0; r < 5; r++)
            {
                s.Hands[s.Turn][r] += s.Get![r] - s.Give![r];
                s.Hands[seat][r] += s.Give[r] - s.Get[r];
            }

            s.Say(BoardText.Get("island_village.traded", s.Names[s.Turn], s.Names[seat]));
            Withdraw(s);
        }
        else if (s.Asked.Count == 0)
        {
            s.Say(BoardText.Get("island_village.nobody_traded"));
            Withdraw(s);
        }
    }

    private void Next(IslandVillageState s)
    {
        s.Turn = (s.Turn + 1) % s.Players;
        s.Phase = "roll";
        s.Bought = [];
        (s.Played, s.Rolled, s.FreeRoads) = (false, false, 0);
        if (s.Turn == 0 && ++s.Round > Rules.MostRounds)
        {
            s.Round = Rules.MostRounds;
            s.Say(BoardText.Get("island_village.winter"));
            s.FinishByScore([.. Enumerable.Range(0, s.Players).Select(i => Points(s, i, true))]);
            return;
        }

        Check(s);
    }

    // ───────── 점수 ─────────

    public static int Points(IslandVillageState s, int seat, bool all)
        => Built(s, seat, 1) + 2 * Built(s, seat, 2) + (s.Longest == seat ? Rules.AwardPoints : 0) + (s.Largest == seat ? Rules.AwardPoints : 0) + (all ? s.Cards[seat].Count(c => c == "treasure") : 0);

    /// <summary>끊기지 않고 이어지는 가장 긴 길. 남의 마을이 있는 모퉁이는 지나지 못한다.</summary>
    public static int RoadLength(IslandVillageState s, int seat)
    {
        var used = new bool[s.Roads.Length];
        int Walk(int corner)
        {
            if (s.Owner[corner] >= 0 && s.Owner[corner] != seat) return 0;
            return From(corner);
        }

        int From(int corner)
        {
            var best = 0;
            foreach (var e in IslandMap.EdgesAt[corner])
            {
                if (s.Roads[e] != seat || used[e]) continue;
                used[e] = true;
                best = Math.Max(best, 1 + Walk(IslandMap.Edges[e][0] == corner ? IslandMap.Edges[e][1] : IslandMap.Edges[e][0]));
                used[e] = false;
            }

            return best;
        }

        return Enumerable.Range(0, s.Owner.Length).Max(From);
    }

    /// <summary>가장 긴 길 · 가장 많은 파수꾼을 다시 가리고, 차례인 사람이 목표에 닿았으면 끝낸다.</summary>
    private static void Check(IslandVillageState s)
    {
        s.Longest = Award(s, s.Longest, [.. Enumerable.Range(0, s.Players).Select(i => RoadLength(s, i))], Rules.LongestFrom, BoardText.Get("island_village.longest_road"));
        s.Largest = Award(s, s.Largest, s.Guards, Rules.GuardsFrom, BoardText.Get("island_village.largest_guard"));
        if (Points(s, s.Turn, true) >= Rules.Goal) s.Finish([.. Enumerable.Range(0, s.Players).Select(i => Points(s, i, true))], [s.Turn]);
    }

    private static int Award(IslandVillageState s, int now, int[] counts, int least, string name)
    {
        var most = counts.Max();
        if (most < least) return -1;
        if (now >= 0 && counts[now] == most) return now;   // 같으면 가진 사람이 지킨다
        if (counts.Count(c => c == most) > 1) return -1;
        var winner = Array.IndexOf(counts, most);
        s.Say(BoardText.Get("island_village.award", s.Names[winner], name, Rules.AwardPoints));
        return winner;
    }

    // ───────── 빈자리 대신 두기 ─────────

    /// <summary>그 모퉁이에서 얻을 수 있는 정도 (숫자마다 나올 확률).</summary>
    private static int Worth(IslandVillageState s, int corner)
        => Enumerable.Range(0, s.Land.Length).Where(h => s.Land[h] >= 0 && IslandMap.Around[h].Contains(corner)).Sum(h => 6 - Math.Abs(7 - s.Number[h]));

    protected override void Auto(IslandVillageState s, int seat, GameContext ctx)
    {
        var hand = s.Hands[seat];
        switch (s.Phase)
        {
            case "village":
                BuildVillage(s, seat, VillageSpots(s, seat).MaxBy(c => Worth(s, c)));
                return;
            case "path":
                BuildRoad(s, seat, ctx.Rng.Pick(RoadSpots(s, seat)));
                return;
            case "roll":
                Roll(s, ctx);
                return;
            case "discard":
                var drop = new int[5];
                for (var i = 0; i < s.Discard[seat]; i++) drop[Enumerable.Range(0, 5).MaxBy(r => hand[r] - drop[r])]++;
                Drop(s, seat, drop);
                return;
            case "raccoon":
                var land = Enumerable.Range(0, s.Land.Length).Where(h => h != s.Raccoon)
                    .MaxBy(h => (Victims(s, seat, h).Count > 0 ? 10 : 0) + 6 - Math.Abs(7 - s.Number[h]) - (IslandMap.Around[h].Any(c => s.Owner[c] == seat) ? 20 : 0));
                Raid(s, seat, land, Victims(s, seat, land) is { Count: > 0 } victims ? ctx.Rng.Pick(victims) : -1, ctx);
                return;
        }

        if (s.Give is not null)
        {
            // 하나 이상 받고, 준 만큼은 돌려받고, 주고도 남을 때만 바꾼다
            Answer(s, seat, Has(hand, s.Get!) && s.Give.Sum() >= s.Get!.Sum() && s.Get!.Zip(hand).All(p => p.First == 0 || p.Second > p.First));
            return;
        }

        if (CanTown(s, seat))
        {
            Pay(s, seat, TownCost);
            s.Size[TownSpots(s, seat).MaxBy(c => Worth(s, c))] = 2;
            s.Say(BoardText.Get("island_village.became_town", s.Names[seat]));
            Check(s);
            return;
        }

        if (CanVillage(s, seat))
        {
            BuildVillage(s, seat, VillageSpots(s, seat).MaxBy(c => Worth(s, c)));
            return;
        }

        // 마을 지을 자리가 없을 때만 길을 늘린다
        if (CanRoad(s, seat) && (s.FreeRoads > 0 || VillageSpots(s, seat).Count == 0))
        {
            var open = RoadSpots(s, seat);
            var toward = open.Where(e => IslandMap.Edges[e].Any(c => Free(s, c))).ToList();
            BuildRoad(s, seat, ctx.Rng.Pick(toward.Count > 0 ? toward : open));
            return;
        }

        if (CanPlay(s, seat, "guard"))
        {
            s.Guards[seat]++;
            s.Played = true;
            s.Cards[seat].Remove("guard");
            s.Phase = "raccoon";
            s.Say($"{s.Names[seat]} — {CardNames["guard"]}");
            Check(s);
            return;
        }

        if (CanCard(s, seat) && hand.Sum() > 4)
        {
            BuyCard(s, seat);
            return;
        }

        // 넘치는 자원은 은행에서 없는 것으로 바꾼다
        var rates = Rates(s, seat);
        var spare = Enumerable.Range(0, 5).FirstOrDefault(r => hand[r] > rates[r], -1);
        var need = Enumerable.Range(0, 5).FirstOrDefault(r => hand[r] == 0 && s.Bank[r] > 0, -1);
        if (spare >= 0 && need >= 0)
        {
            Move(s, seat, spare, -rates[spare]);
            Move(s, seat, need, 1);
            return;
        }

        Next(s);
    }

    protected override object Show(IslandVillageState s, int seat)
    {
        var mine = seat >= 0 && s.Result is null && s.Turn == seat && s.Give is null;
        var building = mine && s.Phase is "main" or "path";
        return new
        {
            lands = IslandMap.Centers.Select((c, h) => new[] { c[0], c[1], s.Land[h], s.Number[h] }),
            corners = IslandMap.Corners,
            edges = IslandMap.Edges,
            ports = IslandMap.PortEdges.Select((e, p) => new[] { e, s.Ports[p] }),
            raccoon = s.Raccoon,
            houses = Enumerable.Range(0, s.Owner.Length).Where(c => s.Owner[c] >= 0).Select(c => new[] { c, s.Owner[c], s.Size[c] }),
            roads = Enumerable.Range(0, s.Roads.Length).Where(e => s.Roads[e] >= 0).Select(e => new[] { e, s.Roads[e] }),
            hand = seat < 0 ? new int[5] : s.Hands[seat],
            cards = seat < 0 ? [] : s.Cards[seat].GroupBy(c => c).OrderBy(g => g.Key).Select(g => new { kind = g.Key, name = CardNames[g.Key], about = About(g.Key), count = g.Count(), playable = s.Result is null && CanPlay(s, seat, g.Key) }).ToArray(),
            counts = s.Hands.Select(h => h.Sum()),
            cardCounts = s.Cards.Select(c => c.Count),
            guards = s.Guards,
            roadLengths = Enumerable.Range(0, s.Players).Select(i => RoadLength(s, i)),
            scores = Enumerable.Range(0, s.Players).Select(i => Points(s, i, i == seat || s.Result is not null)),
            goal = Rules.Goal,
            costs = Costs,
            longest = s.Longest,
            largest = s.Largest,
            turn = s.Turn,
            phase = s.Phase,
            dice = s.Dice,
            rolls = s.Rolls,
            gains = s.Gains,
            discard = seat < 0 ? 0 : s.Discard[seat],
            freeRoads = s.FreeRoads,
            deck = s.Deck.Count,
            bank = s.Bank,
            rates = seat < 0 ? [4, 4, 4, 4, 4] : Rates(s, seat),
            // 지금 놓을 수 있는 자리 (살 수 없으면 비어 있다)
            roadSpots = building && (s.Phase == "path" || CanRoad(s, seat)) ? RoadSpots(s, seat) : [],
            villageSpots = mine && (s.Phase == "village" || CanVillage(s, seat)) ? VillageSpots(s, seat) : [],
            townSpots = mine && CanTown(s, seat) ? TownSpots(s, seat) : [],
            canCard = mine && CanCard(s, seat),
            victims = mine && s.Phase == "raccoon" ? Enumerable.Range(0, s.Land.Length).SelectMany(h => Victims(s, seat, h).Select(v => new[] { h, v })) : [],
            offer = s.Give is null ? null : new { give = s.Give, get = s.Get, asked = s.Asked },
        };
    }
}
