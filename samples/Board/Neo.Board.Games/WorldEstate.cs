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

    private static WorldEstateRules Rules => BoardRules.Current.WorldEstate;
    private static WorldEstateRules.CardAmounts Amount => Rules.Cards;
    private static string[] Buildings => [BoardText.Get("world_estate.land"), BoardText.Get("world_estate.villa"), BoardText.Get("world_estate.building"), BoardText.Get("world_estate.hotel")];

    private static readonly Derived<Tile[]> TilesNow = new(() => [.. Rules.Tiles.Select(t => new Tile(BoardText.Get("world_estate.tile." + t.Id), t.Kind, t.Group, t.Price))]);
    public static Tile[] Tiles => TilesNow.Value;

    public static int FogTile => Find("fog");

    private static int Find(string kind) => Array.FindIndex(Tiles, t => t.Kind == kind);

    private static (string Text, Action<WorldEstate, WorldEstateState, int> Do)[] Cards =>
    [
        (BoardText.Get("world_estate.card_photo", Amount.PhotoPrize), (_, s, i) => s.Money[i] += Amount.PhotoPrize),
        (BoardText.Get("world_estate.card_bag", Amount.FoundBag), (_, s, i) => s.Money[i] += Amount.FoundBag),
        (BoardText.Get("world_estate.card_show", Amount.StreetShow), (_, s, i) => s.Money[i] += Amount.StreetShow),
        (BoardText.Get("world_estate.card_birthday", Amount.BirthdayGift), (_, s, i) =>
        {
            for (var other = 0; other < s.Players; other++)
            {
                if (other == i || s.Out[other]) continue;
                var gift = Math.Min(Amount.BirthdayGift, s.Money[other]);
                s.Money[other] -= gift;
                s.Money[i] += gift;
            }
        }),
        (BoardText.Get("world_estate.card_souvenirs", Amount.Souvenirs), (g, s, i) => g.Pay(s, i, Amount.Souvenirs, -1)),
        (BoardText.Get("world_estate.card_passport", Amount.LostPassport), (g, s, i) => g.Pay(s, i, Amount.LostPassport, -1)),
        (BoardText.Get("world_estate.card_typhoon", Amount.Typhoon), (g, s, i) => g.Pay(s, i, Amount.Typhoon * Lands(s, i).Sum(t => s.Level[t]), -1)),
        (BoardText.Get("world_estate.card_fog"), (_, s, i) => Fog(s, i)),
        (BoardText.Get("world_estate.card_home"), (g, s, i) => g.Go(s, i, 0)),
        (BoardText.Get("world_estate.card_festival"), (g, s, i) => g.Go(s, i, Find("festival"))),
        (BoardText.Get("world_estate.card_flight"), (g, s, i) => g.Go(s, i, Find("fly"))),
        (BoardText.Get("world_estate.card_friend", Tiles[^1].Name), (g, s, i) => g.Go(s, i, Tiles.Length - 1)),
    ];

    public override GameInfo Info => new("world-estate", BoardText.Get("world_estate.name"), BoardText.Get("world_estate.summary"), 2, 4, false);

    protected override void Setup(WorldEstateState s, GameContext ctx)
    {
        s.At = new int[s.Players];
        s.Money = [.. s.Names.Select(_ => Rules.StartMoney)];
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
            ? Rules.SeaRent * Math.Max(1, s.Owner[tile] < 0 ? 1 : Lands(s, s.Owner[tile]).Count(t => Tiles[t].Kind == "resort"))
            : land.Price * Rules.RentPercents[s.Level[tile]] / 100 * (Whole(s, tile) ? 2 : 1);
        return s.Festival == tile ? rent * 2 : rent;
    }

    /// <summary>다음 건물을 올리는 값.</summary>
    private static int BuildCost(int tile) => Tiles[tile].Price * Rules.BuildPercent / 100;

    /// <summary>은행에 팔면 받는 돈: 들인 돈의 salePercent.</summary>
    public static int SaleValue(WorldEstateState s, int tile) => (Tiles[tile].Price + s.Level[tile] * BuildCost(tile)) * Rules.SalePercent / 100;

    /// <summary>가진 돈 + 땅과 건물에 들인 돈.</summary>
    private static int Wealth(WorldEstateState s, int seat) => s.Out[seat] ? 0 : s.Money[seat] + Lands(s, seat).Sum(t => Tiles[t].Price + s.Level[t] * BuildCost(t));

    protected override string? Play(WorldEstateState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        switch (s.Phase, a.Type)
        {
            case ("roll", "roll"):
                Roll(s, seat, ctx);
                return null;
            case ("roll", "fee"):
                if (s.Stuck[seat] == 0) return BoardText.Get("world_estate.not_in_fog");
                if (s.Money[seat] < Rules.FogFee) return BoardText.Get("world_estate.too_little_money");
                s.Money[seat] -= Rules.FogFee;
                s.Stuck[seat] = 0;
                s.Say(BoardText.Get("world_estate.left_fog", s.Names[seat], Rules.FogFee));
                return null;
            case ("buy", "buy"):
                if (s.Money[seat] < Tiles[s.At[seat]].Price) return BoardText.Get("world_estate.too_little_money");
                Buy(s, seat);
                return null;
            case ("build", "build"):
                if (s.Money[seat] < BuildCost(s.At[seat])) return BoardText.Get("world_estate.too_little_money");
                Build(s, seat);
                return null;
            case ("buy" or "build", "skip"):
                Next(s);
                return null;
            case ("sell", "sell"):
                var sold = a.Need("tile");
                if (sold < 0 || sold >= Tiles.Length || s.Owner[sold] != seat) return BoardText.Get("world_estate.choose_own");
                Sell(s, seat, sold);
                return null;
            case ("festival", "festival"):
                var held = a.Need("tile");
                if (held < 0 || held >= Tiles.Length || s.Owner[held] != seat) return BoardText.Get("world_estate.choose_own");
                Hold(s, seat, held);
                return null;
            case ("fly", "fly"):
                var to = a.Need("tile");
                if (to < 0 || to >= Tiles.Length || to == s.At[seat]) return BoardText.Get("world_estate.choose_place");
                Fly(s, seat, to);
                return null;
            default: return BoardText.Get("world_estate.not_now");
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
                s.Say(BoardText.Get("world_estate.fog_stays", s.Names[seat]));
                Next(s);
                return;
            }

            s.Say(BoardText.Get("world_estate.fog_clears", s.Names[seat]));
            s.Stuck[seat] = 0;
            twin = false;   // 풀려난 눈으로는 한 번 더 굴리지 않는다
        }

        s.Again = twin;
        if (twin && ++s.Doubles == 3)
        {
            s.Say(BoardText.Get("world_estate.third_double", s.Names[seat]));
            Fog(s, seat);
            Next(s);
            return;
        }

        s.Say($"{s.Names[seat]} — {s.Dice[0]} + {s.Dice[1]}{(twin ? BoardText.Get("world_estate.double_again") : "")}");
        Go(s, seat, (s.At[seat] + s.Dice.Sum()) % Tiles.Length);
        if (s.Phase == "roll") Next(s);
    }

    private static void Fog(WorldEstateState s, int seat)
    {
        s.At[seat] = FogTile;
        s.Stuck[seat] = Rules.FogTurns;
        s.Again = false;
    }

    /// <summary>앞으로 가서 그 칸의 일을 한다. 고를 것이 남으면 Phase 가 roll 이 아니게 된다.</summary>
    private void Go(WorldEstateState s, int seat, int to)
    {
        if (to <= s.At[seat])
        {
            s.Money[seat] += Rules.Salary;
            s.Say(BoardText.Get("world_estate.salary", s.Names[seat], Rules.Salary));
        }

        s.At[seat] = to;
        var tile = Tiles[to];
        switch (tile.Kind)
        {
            case "fog":
                Fog(s, seat);
                s.Say(BoardText.Get("world_estate.fogged", s.Names[seat]));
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
                s.Say(BoardText.Get("world_estate.will_fly", s.Names[seat]));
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
            s.Say(BoardText.Get("world_estate.paid", s.Names[seat], to < 0 ? BoardText.Get("world_estate.bank") : s.Names[to], amount));
            return;
        }

        if (s.Money[seat] + Lands(s, seat).Sum(t => SaleValue(s, t)) >= amount)
        {
            (s.Phase, s.Owed, s.OwedTo) = ("sell", amount, to);
            s.Say(BoardText.Get("world_estate.must_sell", s.Names[seat], amount));
            return;
        }

        foreach (var tile in Lands(s, seat).ToList()) Release(s, tile, seat);
        if (to >= 0) s.Money[to] += s.Money[seat];
        s.Money[seat] = 0;
        s.Out[seat] = true;
        s.Again = false;
        s.Say(BoardText.Get("world_estate.bankrupt", s.Names[seat]));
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
        s.Say(BoardText.Get("world_estate.bought", s.Names[seat], Tiles[tile].Name, Whole(s, tile) ? BoardText.Get("world_estate.whole_color") : ""));
        Next(s);
    }

    private void Build(WorldEstateState s, int seat)
    {
        var tile = s.At[seat];
        s.Money[seat] -= BuildCost(tile);
        s.Level[tile]++;
        s.Say(BoardText.Get("world_estate.built", s.Names[seat], Tiles[tile].Name, Buildings[s.Level[tile]]));
        Next(s);
    }

    private void Sell(WorldEstateState s, int seat, int tile)
    {
        s.Say(BoardText.Get("world_estate.sold", s.Names[seat], Tiles[tile].Name, SaleValue(s, tile)));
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
        s.Say(BoardText.Get("world_estate.festival", s.Names[seat], Tiles[tile].Name));
        Next(s);
    }

    private void Fly(WorldEstateState s, int seat, int to)
    {
        s.Card = null;
        s.Phase = "roll";
        s.Say(BoardText.Get("world_estate.flew", s.Names[seat], Tiles[to].Name));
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
        if (s.Round > Rules.Rounds)
        {
            s.Round = Rules.Rounds;
            s.Say(BoardText.Get("world_estate.rounds_over"));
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
        rounds = Rules.Rounds,
        cost = s.Phase switch { "buy" => Tiles[s.At[s.Turn]].Price, "build" => BuildCost(s.At[s.Turn]), "sell" => s.Owed, _ => 0 },
        fee = Rules.FogFee,
        card = s.Card,
    };
}
