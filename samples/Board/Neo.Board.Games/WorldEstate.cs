namespace Neo.Board.Games;

public sealed class WorldEstateState : GameState
{
    public int[] At = [];
    public int[] Money = [];
    public bool[] Out = [];

    /// <summary>안개 공항에서 더 쉬어야 하는 차례 수.</summary>
    public int[] Stuck = [];

    /// <summary>땅마다 주인 (없으면 -1) 과 건물 (0 빈 땅 · 1 별장 · 2 빌딩 · 3 호텔).</summary>
    public int[] Owner = [];
    public int[] Level = [];

    /// <summary>축제가 열린 땅 (없으면 -1).</summary>
    public int Festival = -1;

    public int Turn;

    /// <summary>roll 굴리기 · buy 살지 · build 지을지 · sell 팔아서 갚기 · festival 축제 열 곳 · fly 갈 곳.</summary>
    public string Phase = "roll";

    public int[] Dice = [];
    public int Rolls;
    public int Doubles;
    public bool Again;
    public int Round = 1;

    /// <summary>갚을 돈과 받을 자리 (은행은 -1).</summary>
    public int Owed;
    public int OwedTo = -1;

    public List<int> Deck = [];

    /// <summary>방금 뽑은 행운 카드의 글.</summary>
    public string? Card;
}

/// <summary>세계 땅부자: 주사위로 세계를 돌며 도시를 사고 건물을 올려 통행료를 받는다.</summary>
public sealed class WorldEstate : BoardGame<WorldEstateState>
{
    /// <summary>판의 칸. Kind: start · city · resort · card · fog · festival · fly.</summary>
    public sealed record Tile(string Name, string Kind, int Group = -1, int Price = 0);

    public const int Rounds = 20;
    public const int FogTile = 7;
    public const int FogFee = 50;
    private const int StartMoney = 1500;
    private const int Salary = 200;
    private const int Resort = 6;

    /// <summary>빈 땅 · 별장 · 빌딩 · 호텔의 통행료 (땅값의 백분율).</summary>
    private static readonly int[] RentRates = [20, 60, 120, 200];
    private static readonly string[] Buildings = ["땅", "별장", "빌딩", "호텔"];

    public static readonly Tile[] Tiles =
    [
        new("출발", "start"),
        new("하노이", "city", 0, 60), new("마닐라", "city", 0, 60), new("행운 카드", "card"), new("방콕", "city", 0, 80), new("제주 바다", "resort", Resort, 150), new("카이로", "city", 1, 100),
        new("안개 공항", "fog"),
        new("아테네", "city", 1, 100), new("이스탄불", "city", 1, 120), new("프라하", "city", 2, 140), new("행운 카드", "card"), new("빈", "city", 2, 140), new("베를린", "city", 2, 160),
        new("세계 축제", "festival"),
        new("상파울루", "city", 3, 180), new("하와이 바다", "resort", Resort, 150), new("토론토", "city", 3, 180), new("시드니", "city", 3, 200), new("마드리드", "city", 4, 240), new("행운 카드", "card"),
        new("전세기", "fly"),
        new("로마", "city", 4, 240), new("런던", "city", 4, 260), new("파리", "city", 5, 300), new("몰디브 바다", "resort", Resort, 150), new("뉴욕", "city", 5, 320), new("서울", "city", 5, 350),
    ];

    private static readonly (string Text, Action<WorldEstate, WorldEstateState, int> Do)[] Cards =
    [
        ("여행 사진이 상을 받았습니다. 100만을 받습니다.", (_, s, i) => s.Money[i] += 100),
        ("잃어버린 가방을 찾았습니다. 50만을 받습니다.", (_, s, i) => s.Money[i] += 50),
        ("길거리 공연이 대성공! 150만을 받습니다.", (_, s, i) => s.Money[i] += 150),
        ("생일입니다! 모두에게 30만씩 받습니다.", (_, s, i) =>
        {
            for (var other = 0; other < s.Players; other++)
            {
                if (other == i || s.Out[other]) continue;
                var gift = Math.Min(30, s.Money[other]);
                s.Money[other] -= gift;
                s.Money[i] += gift;
            }
        }),
        ("기념품을 너무 많이 샀습니다. 50만을 냅니다.", (g, s, i) => g.Pay(s, i, 50, -1)),
        ("여권을 잃어버렸습니다. 100만을 냅니다.", (g, s, i) => g.Pay(s, i, 100, -1)),
        ("태풍이 지나갔습니다. 건물 하나에 30만씩 고칩니다.", (g, s, i) => g.Pay(s, i, 30 * Lands(s, i).Sum(t => s.Level[t]), -1)),
        ("비행기가 안개에 묶였습니다. 안개 공항으로 갑니다.", (_, s, i) => Fog(s, i)),
        ("고향에서 부릅니다. 출발로 갑니다.", (g, s, i) => g.Go(s, i, 0)),
        ("축제에 초대받았습니다. 세계 축제로 갑니다.", (g, s, i) => g.Go(s, i, 14)),
        ("공짜 비행기표! 전세기로 갑니다.", (g, s, i) => g.Go(s, i, 21)),
        ("친구가 서울로 초대했습니다.", (g, s, i) => g.Go(s, i, 27)),
    ];

    public override GameInfo Info { get; } = new("world-estate", "세계 땅부자", "세계를 돌며 도시를 사고 건물을 올려 통행료를 받으세요.", 2, 4, false);

    protected override int TurnSeconds => 45;

    protected override void Setup(WorldEstateState s, GameContext ctx)
    {
        s.At = new int[s.Players];
        s.Money = [.. s.Names.Select(_ => StartMoney)];
        s.Out = new bool[s.Players];
        s.Stuck = new int[s.Players];
        s.Owner = [.. Tiles.Select(_ => -1)];
        s.Level = new int[Tiles.Length];
        s.Deck = ctx.Rng.Shuffled(Enumerable.Range(0, Cards.Length));
    }

    protected override IReadOnlyList<int> Turn(WorldEstateState s) => [s.Turn];

    private static IEnumerable<int> Lands(WorldEstateState s, int seat) => Enumerable.Range(0, Tiles.Length).Where(t => s.Owner[t] == seat);

    private static bool Whole(WorldEstateState s, int tile)
        => s.Owner[tile] >= 0 && Enumerable.Range(0, Tiles.Length).Where(t => Tiles[t].Group == Tiles[tile].Group).All(t => s.Owner[t] == s.Owner[tile]);

    /// <summary>지금 그 땅에 서면 내는 돈. 주인이 없으면 샀을 때의 값.</summary>
    public static int Rent(WorldEstateState s, int tile)
    {
        var land = Tiles[tile];
        if (land.Price == 0) return 0;
        var rent = land.Kind == "resort"
            ? 50 * Math.Max(1, s.Owner[tile] < 0 ? 1 : Lands(s, s.Owner[tile]).Count(t => Tiles[t].Kind == "resort"))
            : land.Price * RentRates[s.Level[tile]] / 100 * (Whole(s, tile) ? 2 : 1);
        return s.Festival == tile ? rent * 2 : rent;
    }

    /// <summary>다음 건물을 올리는 값.</summary>
    private static int BuildCost(int tile) => Tiles[tile].Price / 2;

    /// <summary>은행에 팔면 받는 돈: 들인 돈의 절반.</summary>
    public static int SaleValue(WorldEstateState s, int tile) => (Tiles[tile].Price + s.Level[tile] * BuildCost(tile)) / 2;

    /// <summary>가진 돈 + 땅과 건물에 들인 돈.</summary>
    private static int Wealth(WorldEstateState s, int seat) => s.Out[seat] ? 0 : s.Money[seat] + Lands(s, seat).Sum(t => Tiles[t].Price + s.Level[t] * BuildCost(t));

    protected override string? Play(WorldEstateState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return "내 차례가 아닙니다.";
        switch (s.Phase, a.Type)
        {
            case ("roll", "roll"):
                Roll(s, seat, ctx);
                return null;
            case ("roll", "fee"):
                if (s.Stuck[seat] == 0) return "안개에 묶여 있지 않습니다.";
                if (s.Money[seat] < FogFee) return "돈이 모자랍니다.";
                s.Money[seat] -= FogFee;
                s.Stuck[seat] = 0;
                s.Say($"{s.Names[seat]} — {FogFee}만을 내고 안개 공항을 나섭니다.");
                return null;
            case ("buy", "buy"):
                if (s.Money[seat] < Tiles[s.At[seat]].Price) return "돈이 모자랍니다.";
                Buy(s, seat);
                return null;
            case ("build", "build"):
                if (s.Money[seat] < BuildCost(s.At[seat])) return "돈이 모자랍니다.";
                Build(s, seat);
                return null;
            case ("buy" or "build", "skip"):
                Next(s);
                return null;
            case ("sell", "sell"):
                var sold = a.Need("tile");
                if (sold < 0 || sold >= Tiles.Length || s.Owner[sold] != seat) return "내 땅을 고르세요.";
                Sell(s, seat, sold);
                return null;
            case ("festival", "festival"):
                var held = a.Need("tile");
                if (held < 0 || held >= Tiles.Length || s.Owner[held] != seat) return "내 땅을 고르세요.";
                Hold(s, seat, held);
                return null;
            case ("fly", "fly"):
                var to = a.Need("tile");
                if (to < 0 || to >= Tiles.Length || to == s.At[seat]) return "갈 곳을 고르세요.";
                Fly(s, seat, to);
                return null;
            default: return "지금은 할 수 없습니다.";
        }
    }

    private void Roll(WorldEstateState s, int seat, GameContext ctx)
    {
        s.Dice = [ctx.Rng.Next(1, 7), ctx.Rng.Next(1, 7)];
        s.Rolls++;
        s.Card = null;
        var twin = s.Dice[0] == s.Dice[1];
        if (s.Stuck[seat] > 0)
        {
            if (!twin && --s.Stuck[seat] > 0)
            {
                s.Say($"{s.Names[seat]} — 안개가 걷히지 않습니다.");
                Next(s);
                return;
            }

            s.Say($"{s.Names[seat]} — 안개가 걷혀 출발합니다.");
            s.Stuck[seat] = 0;
            twin = false;   // 풀려난 눈으로는 한 번 더 굴리지 않는다
        }

        s.Again = twin;
        if (twin && ++s.Doubles == 3)
        {
            s.Say($"{s.Names[seat]} — 같은 눈이 세 번! 안개 공항으로 갑니다.");
            Fog(s, seat);
            Next(s);
            return;
        }

        s.Say($"{s.Names[seat]} — {s.Dice[0]} + {s.Dice[1]}{(twin ? " (같은 눈, 한 번 더)" : "")}");
        Go(s, seat, (s.At[seat] + s.Dice.Sum()) % Tiles.Length);
        if (s.Phase == "roll") Next(s);
    }

    private static void Fog(WorldEstateState s, int seat)
    {
        s.At[seat] = FogTile;
        s.Stuck[seat] = 2;
        s.Again = false;
    }

    /// <summary>앞으로 가서 그 칸의 일을 한다. 고를 것이 남으면 Phase 가 roll 이 아니게 된다.</summary>
    private void Go(WorldEstateState s, int seat, int to)
    {
        if (to <= s.At[seat])
        {
            s.Money[seat] += Salary;
            s.Say($"{s.Names[seat]} — 출발을 지나 {Salary}만을 받습니다.");
        }

        s.At[seat] = to;
        var tile = Tiles[to];
        switch (tile.Kind)
        {
            case "fog":
                Fog(s, seat);
                s.Say($"{s.Names[seat]} — 안개 공항에 묶였습니다.");
                break;
            case "card":
                var drawn = s.Deck.Pop();
                s.Deck.Insert(0, drawn);   // 쓴 카드는 맨 밑으로
                var card = Cards[drawn];
                s.Card = card.Text;
                s.Say($"{s.Names[seat]} — {card.Text}");
                card.Do(this, s, seat);
                break;
            case "festival":
                if (Lands(s, seat).Any()) s.Phase = "festival";
                break;
            case "fly":
                s.Say($"{s.Names[seat]} — 다음 차례에 전세기로 어디든 갑니다.");
                s.Again = false;
                break;
            case "city" or "resort":
                if (s.Owner[to] < 0)
                {
                    if (s.Money[seat] >= tile.Price) s.Phase = "buy";
                }
                else if (s.Owner[to] != seat) Pay(s, seat, Rent(s, to), s.Owner[to]);
                else if (tile.Kind == "city" && s.Level[to] < 3 && s.Money[seat] >= BuildCost(to)) s.Phase = "build";
                break;
        }
    }

    /// <summary>돈을 낸다. 모자라면 땅을 팔게 하고, 다 팔아도 모자라면 파산이다.</summary>
    private void Pay(WorldEstateState s, int seat, int amount, int to)
    {
        if (amount == 0) return;
        if (s.Money[seat] >= amount)
        {
            s.Money[seat] -= amount;
            if (to >= 0) s.Money[to] += amount;
            s.Say($"{s.Names[seat]} → {(to < 0 ? "은행" : s.Names[to])} {amount}만");
            return;
        }

        if (s.Money[seat] + Lands(s, seat).Sum(t => SaleValue(s, t)) >= amount)
        {
            (s.Phase, s.Owed, s.OwedTo) = ("sell", amount, to);
            s.Say($"{s.Names[seat]} — {amount}만을 내려면 땅을 팔아야 합니다.");
            return;
        }

        foreach (var tile in Lands(s, seat).ToList()) Release(s, tile, seat);
        if (to >= 0) s.Money[to] += s.Money[seat];
        s.Money[seat] = 0;
        s.Out[seat] = true;
        s.Again = false;
        s.Say($"{s.Names[seat]} — 파산했습니다.");
    }

    /// <summary>은행에 판다.</summary>
    private static void Release(WorldEstateState s, int tile, int seat)
    {
        s.Money[seat] += SaleValue(s, tile);
        (s.Owner[tile], s.Level[tile]) = (-1, 0);
        if (s.Festival == tile) s.Festival = -1;
    }

    private void Buy(WorldEstateState s, int seat)
    {
        var tile = s.At[seat];
        s.Money[seat] -= Tiles[tile].Price;
        s.Owner[tile] = seat;
        s.Say($"{s.Names[seat]} — {Tiles[tile].Name} 구입{(Whole(s, tile) ? "! 같은 색을 모두 모았습니다." : "")}");
        Next(s);
    }

    private void Build(WorldEstateState s, int seat)
    {
        var tile = s.At[seat];
        s.Money[seat] -= BuildCost(tile);
        s.Level[tile]++;
        s.Say($"{s.Names[seat]} — {Tiles[tile].Name}에 {Buildings[s.Level[tile]]}");
        Next(s);
    }

    private void Sell(WorldEstateState s, int seat, int tile)
    {
        s.Say($"{s.Names[seat]} — {Tiles[tile].Name} 팔기 (+{SaleValue(s, tile)}만)");
        Release(s, tile, seat);
        if (s.Money[seat] < s.Owed) return;
        var (owed, to) = (s.Owed, s.OwedTo);
        (s.Phase, s.Owed, s.OwedTo) = ("roll", 0, -1);
        Pay(s, seat, owed, to);
        Next(s);
    }

    private void Hold(WorldEstateState s, int seat, int tile)
    {
        s.Festival = tile;
        s.Say($"{s.Names[seat]} — {Tiles[tile].Name}에서 축제! 통행료가 두 배입니다.");
        Next(s);
    }

    private void Fly(WorldEstateState s, int seat, int to)
    {
        s.Card = null;
        s.Phase = "roll";
        s.Say($"{s.Names[seat]} — 전세기로 {Tiles[to].Name}에 갑니다.");
        Go(s, seat, to);
        if (s.Phase == "roll") Next(s);
    }

    /// <summary>이 사람의 일이 끝났다: 같은 눈이면 한 번 더, 아니면 다음 사람. 한 사람만 남거나 정한 바퀴가 지나면 끝난다.</summary>
    private void Next(WorldEstateState s)
    {
        s.Phase = "roll";
        if (Enumerable.Range(0, s.Players).Count(i => !s.Out[i]) == 1)
        {
            s.FinishByScore([.. Enumerable.Range(0, s.Players).Select(i => Wealth(s, i))]);
            return;
        }

        if (s.Again)
        {
            s.Again = false;
            return;
        }

        s.Doubles = 0;
        do
        {
            s.Turn = (s.Turn + 1) % s.Players;
            if (s.Turn == 0) s.Round++;
        }
        while (s.Out[s.Turn]);
        if (s.Round > Rounds)
        {
            s.Round = Rounds;
            s.Say("정한 바퀴가 끝나 재산을 셉니다.");
            s.FinishByScore([.. Enumerable.Range(0, s.Players).Select(i => Wealth(s, i))]);
            return;
        }

        if (Tiles[s.At[s.Turn]].Kind == "fly") s.Phase = "fly";
    }

    protected override void Auto(WorldEstateState s, int seat, GameContext ctx)
    {
        var here = s.At[seat];
        switch (s.Phase)
        {
            case "roll": Roll(s, seat, ctx); break;
            case "buy": if (s.Money[seat] - Tiles[here].Price >= 100) Buy(s, seat); else Next(s); break;
            case "build": if (s.Money[seat] - BuildCost(here) >= 150) Build(s, seat); else Next(s); break;
            case "sell": Sell(s, seat, Lands(s, seat).MinBy(t => SaleValue(s, t))); break;
            case "festival": Hold(s, seat, Lands(s, seat).MaxBy(t => Rent(s, t))); break;
            default:
                var free = Enumerable.Range(0, Tiles.Length).Where(t => Tiles[t].Price > 0 && s.Owner[t] < 0 && Tiles[t].Price <= s.Money[seat] - 100).ToList();
                Fly(s, seat, free.Count == 0 ? 0 : free.MaxBy(t => Tiles[t].Price));
                break;
        }
    }

    protected override object Show(WorldEstateState s, int seat) => new
    {
        tiles = Tiles,
        owner = s.Owner,
        level = s.Level,
        rent = Tiles.Select((_, t) => Rent(s, t)),
        sale = Tiles.Select((_, t) => s.Owner[t] < 0 ? 0 : SaleValue(s, t)),
        festival = s.Festival,
        at = s.At,
        money = s.Money,
        wealth = Enumerable.Range(0, s.Players).Select(i => Wealth(s, i)),
        @out = s.Out,
        stuck = s.Stuck,
        turn = s.Turn,
        phase = s.Phase,
        dice = s.Dice,
        rolls = s.Rolls,
        round = s.Round,
        rounds = Rounds,
        cost = s.Phase switch { "buy" => Tiles[s.At[s.Turn]].Price, "build" => BuildCost(s.At[s.Turn]), "sell" => s.Owed, _ => 0 },
        fee = FogFee,
        card = s.Card,
    };
}
