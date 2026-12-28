using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Tests;

public class GameTests
{
    private static string[] Names(int n) => [.. Enumerable.Range(0, n).Select(i => "P" + i)];

    private static GameAction Do(object action) => new(JsonSerializer.SerializeToElement(action));

    public static TheoryData<string, int> EveryGameAndSize()
    {
        var data = new TheoryData<string, int>();
        foreach (var game in GameCatalog.All)
            for (var n = game.Info.MinPlayers; n <= game.Info.MaxPlayers; n++) data.Add(game.Info.Id, n);
        return data;
    }

    /// <summary>모두 자리를 비운 판을 끝까지: 반드시 끝나고, 도중에 카드 · 타일이 늘거나 줄지 않고, 저장했다 되살려도 같다.</summary>
    [Theory, MemberData(nameof(EveryGameAndSize))]
    public void Unattended_games_reach_an_end_without_losing_pieces(string id, int players)
    {
        var game = GameCatalog.Find(id)!;
        for (var seed = 0; seed < 25; seed++)
        {
            var rng = new Random(seed * 1000 + players);
            var now = 1_000_000L;
            var s = game.Start(Names(players), new GameContext(now, rng));
            Array.Fill(s.Away, true);
            var total = Pieces(s);
            var steps = 0;
            while (s.Result is null)
            {
                Assert.True(++steps < 20_000, $"{id} seed {seed}: 끝나지 않습니다");
                var next = game.NextTick(s);
                Assert.NotNull(next);
                now = Math.Max(now + 1, next.Value);
                game.Tick(s, new GameContext(now, rng));
                Assert.Equal(total, Pieces(s));
                if (steps % 50 == 0)
                {
                    var saved = game.Save(s);
                    s = game.Load(saved);
                    Assert.Equal(saved, game.Save(s));
                    for (var seat = -1; seat < players; seat++) JsonSerializer.Serialize(game.View(s, seat));
                }
            }

            if (s is not (LuckyDrawState or RaceState)) Assert.NotEmpty(s.Result.Winners);   // 뽑기와 혼자 풀다 만 퍼즐은 이긴 자리가 없을 수 있다
            Assert.Equal(players, s.Result.Scores.Length);
            Assert.Null(game.NextTick(s));
            for (var seat = 0; seat < players; seat++) JsonSerializer.Serialize(game.View(s, seat));
        }
    }

    private static int Pieces(GameState state) => state switch
    {
        ColorCardsState s => s.Deck.Count + s.Discard.Count + s.Hands.Sum(h => h.Count),
        TileRummyState s => s.Pool.Concat(s.Hands.SelectMany(h => h)).Concat(s.Table.SelectMany(t => t)).Distinct().Count(),
        GemMerchantState s => s.Bank.Sum() + s.Gems.Sum(g => g.Sum()) + 100 * (s.Decks.Sum(d => d.Count) + s.Market.Sum(m => m.Count(c => c >= 0)) + s.Cards.Sum(c => c.Count) + s.Reserved.Sum(r => r.Count)),
        SecretCodeState s => s.Pool.Count + s.Rows.Sum(r => r.Count) + s.Loose.Sum(l => l.Count),
        WildShootoutState s => s.Deck.Concat(s.Discard).Concat(s.Open).Concat(s.Gunmen.SelectMany(g => g.Hand.Concat(g.Table))).Distinct().Count(),
        CornerBlocksState s => s.Board.Count(c => c > 0) + s.Left.Sum(l => l.Sum(p => BlockPieces.All[p].Length)),
        IslandVillageState s => s.Bank.Sum() + s.Hands.Sum(h => h.Sum()),
        FruitBellState s => s.Decks.Sum(d => d.Count) + s.Piles.Sum(p => p.Count),
        _ => 0,
    };

    /// <summary>엉뚱한 요청은 예외 없이 거절하고 상태를 바꾸지 않는다.</summary>
    [Theory, MemberData(nameof(EveryGameAndSize))]
    public void Malformed_actions_are_refused(string id, int players)
    {
        var game = GameCatalog.Find(id)!;
        var ctx = new GameContext(1_000_000, new Random(1));
        var s = game.Start(Names(players), ctx);
        var before = game.Save(s);
        object[] bad =
        [
            new { }, new { type = 3 }, new { type = "nope" }, new { type = "play" }, new { type = "play", card = -1 }, new { type = "play", card = 999, target = 99 }, new { type = "play", sets = 1 },
            new { type = "play", sets = new[] { new[] { 1, 1, 1 } } }, new { type = "place", index = -5 }, new { type = "place", x = 0, y = 0, rot = 0 }, new { type = "place", value = 9 },
            new { type = "guess", seat = -1, index = 0, number = 3 }, new { type = "take", colors = new[] { 9 } }, new { type = "buy", card = 9999 }, new { type = "reserve", tier = 7 },
            new { type = "rotate", piece = 999 }, new { type = "discard", cards = new[] { 1 } }, new { type = "return", gems = new[] { 1 } }, "text",
        ];
        for (var seat = 0; seat < players; seat++)
            foreach (var action in bad) Assert.NotNull(game.Act(s, seat, Do(action), ctx));
        Assert.Equal(before, game.Save(s));
    }

    // ── 숫자 타일 러미 ──

    private static int Tile(int color, int number, int copy = 0) => color * 26 + copy * 13 + number - 1;

    [Fact]
    public void Rummy_sets_are_groups_or_runs_with_jokers_filling_gaps()
    {
        Assert.Equal(21, TileRummy.Arrange([Tile(0, 7), Tile(1, 7), Tile(2, 7)])!.Value.Value);
        Assert.Null(TileRummy.Arrange([Tile(0, 7), Tile(0, 7, 1), Tile(2, 7)]));      // 같은 색 두 장
        Assert.Null(TileRummy.Arrange([Tile(0, 7), Tile(0, 8)]));
        Assert.Null(TileRummy.Arrange([Tile(0, 12), Tile(0, 13), Tile(0, 1)]));       // 13 다음은 1 이 아니다
        var run = TileRummy.Arrange([Tile(0, 6), 104, Tile(0, 4)])!.Value;
        Assert.Equal((15, 104), (run.Value, run.Tiles[1]));
        Assert.Equal(36, TileRummy.Arrange([Tile(0, 12), Tile(0, 13), 105])!.Value.Value);   // 위로 못 늘이면 아래로
        Assert.Null(TileRummy.Arrange([Tile(0, 1), Tile(1, 2), Tile(2, 3)]));
        Assert.Equal(32, TileRummy.Arrange([Tile(0, 8), Tile(1, 8), Tile(2, 8), 104])!.Value.Value);
    }

    [Fact]
    public void Rummy_requires_thirty_points_first_and_then_allows_rearranging()
    {
        var game = new TileRummy();
        var ctx = new GameContext(0, new Random(3));
        var s = (TileRummyState)game.Start(Names(2), ctx);
        s.Turn = 0;
        s.Table = [[Tile(3, 1), Tile(3, 2), Tile(3, 3), Tile(3, 4)]];
        s.Hands[0] = [Tile(0, 10), Tile(1, 10), Tile(2, 10), Tile(0, 4), Tile(1, 4), Tile(0, 1)];
        int[][] table = [[Tile(3, 1), Tile(3, 2), Tile(3, 3), Tile(3, 4)]];
        int[] tens = [Tile(0, 10), Tile(1, 10), Tile(2, 10)];

        // 30 이 안 되거나 남의 세트를 건드리면 거절
        Assert.Contains("건드릴 수 없습니다", game.Act(s, 0, Do(new { type = "play", sets = new[] { new[] { Tile(3, 1), Tile(3, 2), Tile(3, 3) }, [Tile(3, 4), Tile(0, 4), Tile(1, 4)], tens } }), ctx));
        Assert.Contains("모두 바닥에", game.Act(s, 0, Do(new { type = "play", sets = new[] { tens } }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "play", sets = new[] { table[0], tens } }), ctx));
        Assert.True(s.Opened[0]);

        s.Turn = 0;
        Assert.Null(game.Act(s, 0, Do(new { type = "play", sets = new[] { new[] { Tile(3, 1), Tile(3, 2), Tile(3, 3) }, [Tile(3, 4), Tile(0, 4), Tile(1, 4)], tens } }), ctx));
        Assert.Equal([Tile(0, 1)], s.Hands[0]);
        Assert.Equal("내 패에 없는 타일입니다.", Refused(game, s, 1, new { type = "play", sets = s.Table.Append([Tile(0, 1), Tile(0, 2), Tile(0, 3)]) }, ctx));
    }

    private static string? Refused(IBoardGame game, GameState s, int seat, object action, GameContext ctx) => game.Act(s, seat, Do(action), ctx);

    // ── 컬러 원카드 ──

    [Fact]
    public void Color_cards_punish_a_forgotten_call_and_restrict_the_four_card_wild()
    {
        var game = new ColorCards();
        var ctx = new GameContext(0, new Random(3));
        var s = (ColorCardsState)game.Start(Names(3), ctx);
        (s.Turn, s.Color, s.Discard) = (0, 'r', ["r5"]);
        s.Hands[0] = ["wD", "r7"];
        Assert.NotNull(game.Act(s, 0, Do(new { type = "play", card = "wD", color = "b" }), ctx));   // 빨강이 있으면 못 낸다
        Assert.NotNull(game.Act(s, 1, Do(new { type = "play", card = "r7" }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = "r7" }), ctx));
        Assert.Equal((0, 1), (s.Forgot, s.Turn));
        Assert.Null(game.Act(s, 2, Do(new { type = "catch" }), ctx));
        Assert.Equal(3, s.Hands[0].Count);

        // 네 장 만능: 다음 사람이 네 장 받고 건너뛴다
        (s.Turn, s.Color, s.Discard) = (0, 'r', ["r5"]);
        s.Hands[0] = ["wD", "g7", "g8"];
        var before = s.Hands[1].Count;
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = "wD", color = "g" }), ctx));
        Assert.Equal((before + 4, 2, 'g'), (s.Hands[1].Count, s.Turn, s.Color));
        Assert.False(ColorCards.Fits(s, "bD"));   // 만능의 D 와 +2 의 D 는 다른 것
    }

    // ── 주사위 카지노 ──

    [Fact]
    public void Casino_ties_cancel_each_other()
    {
        Assert.Equal([2, 3], DiceCasino.Payees([3, 3, 2, 1]));
        Assert.Empty(DiceCasino.Payees([2, 2, 0]));
        Assert.Equal([1, 0], DiceCasino.Payees([1, 4, 0]));
    }

    // ── 비밀 코드 ──

    [Fact]
    public void Secret_code_hides_numbers_and_reveals_the_drawn_tile_on_a_wrong_guess()
    {
        var game = new SecretCode();
        var ctx = new GameContext(0, new Random(5));
        var s = (SecretCodeState)game.Start(Names(2), ctx);
        s.Loose = [[], []];
        s.Rows = [[new() { Number = 1, Black = true }, new() { Number = 6 }], [new() { Number = 3 }, new() { Number = 9, Black = true }]];
        s.Pool = [new() { Number = 4, Black = true }];
        (s.Turn, s.Phase) = (0, "draw");

        var view = JsonSerializer.SerializeToElement(game.View(s, 0));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("rows")[1][0].GetProperty("number").ValueKind);
        Assert.Equal(1, view.GetProperty("rows")[0][0].GetProperty("number").GetInt32());

        Assert.NotNull(game.Act(s, 0, Do(new { type = "draw", black = false }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "draw", black = true }), ctx));
        Assert.Equal(1, s.Fresh);   // 1 · 4 · 6
        Assert.NotNull(game.Act(s, 0, Do(new { type = "stop" }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "guess", seat = 1, index = 0, number = 3 }), ctx));
        Assert.Equal("more", s.Phase);
        Assert.Null(game.Act(s, 0, Do(new { type = "guess", seat = 1, index = 1, number = 8 }), ctx));
        Assert.True(s.Rows[0][1].Open);
        Assert.Equal((1, "guess"), (s.Turn, s.Phase));   // 더미가 비어 뽑지 않고 추리
        Assert.Null(game.Act(s, 1, Do(new { type = "guess", seat = 0, index = 0, number = 0 }), ctx));
        Assert.Equal("penalty", s.Phase);
        Assert.Null(game.Act(s, 1, Do(new { type = "reveal", index = 1 }), ctx));
        Assert.Equal([0], s.Result!.Winners);   // 스스로 마지막 타일을 밝혔다
    }

    // ── 보석 상인 ──

    [Fact]
    public void Gem_cards_are_complete_and_gold_covers_what_is_missing()
    {
        Assert.Equal([40, 30, 20], GemMerchant.AllCards.GroupBy(c => c.Tier).Select(g => g.Count()));
        Assert.All(GemMerchant.AllCards, c => Assert.InRange(c.Cost.Sum(), 3, 14));

        var game = new GemMerchant();
        var ctx = new GameContext(0, new Random(5));
        var s = (GemMerchantState)game.Start(Names(2), ctx);
        s.Turn = 0;
        Assert.NotNull(game.Act(s, 0, Do(new { type = "take", colors = new[] { 0, 1 } }), ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "take", colors = new[] { 5, 1, 2 } }), ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "pass" }), ctx));
        var card = s.Market[0][0];
        var cost = GemMerchant.AllCards[card].Cost;
        s.Gems[0] = [.. cost, 0];
        var first = Array.FindIndex(cost, c => c > 0);
        s.Gems[0][first]--;
        Assert.NotNull(game.Act(s, 0, Do(new { type = "buy", card }), ctx));
        s.Gems[0][5] = 1;
        Assert.Null(game.Act(s, 0, Do(new { type = "buy", card }), ctx));
        Assert.Equal(0, s.Gems[0].Sum());
        Assert.Equal([card], s.Cards[0]);

        s.Turn = 0;
        s.Gems[0] = [2, 2, 2, 2, 1, 0];
        Assert.Null(game.Act(s, 0, Do(new { type = "take", colors = new[] { 0, 1, 2 } }), ctx));
        Assert.True(s.Returning);
        Assert.NotNull(game.Act(s, 0, Do(new { type = "return", gems = new[] { 1, 0, 0, 0, 0, 0 } }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "return", gems = new[] { 1, 1, 0, 0, 0, 0 } }), ctx));
        Assert.Equal((10, 1), (s.Gems[0].Sum(), s.Turn));
    }

    // ── 성과 길 ──

    [Fact]
    public void Castle_tiles_are_well_formed()
    {
        Assert.Equal(72, CastleRoads.Kinds.Sum(k => k.Count));
        foreach (var kind in CastleRoads.Kinds)
        {
            // 도시가 아닌 변의 반쪽은 모두 정확히 한 들판에
            var halves = Enumerable.Range(0, 8).Where(h => kind.Edge(h / 2) != 'C').ToList();
            Assert.Equal(halves, kind.Fields.SelectMany(f => f).Order());
            Assert.Equal(kind.Fields.Length, kind.FieldCities.Length);
        }
    }

    [Fact]
    public void Finished_city_and_road_score_and_return_followers()
    {
        var game = new CastleRoads();
        var ctx = new GameContext(0, new Random(5));
        var s = (CastleRoadsState)game.Start(Names(2), ctx);
        int Kind(string id) => CastleRoads.Kinds.ToList().FindIndex(k => k.Id == id);
        (s.Turn, s.Current) = (0, Kind("E"));

        // 시작 타일(북쪽 도시) 위에 도시가 남쪽을 보게 → 두 장짜리 도시 완성 4점
        Assert.NotNull(game.Act(s, 0, Do(new { type = "place", x = 0, y = -1, rot = 0 }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "place", x = 0, y = -1, rot = 2 }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "follower", feature = 0 }), ctx));
        Assert.Equal(4, s.Scores[0]);
        Assert.Empty(s.Followers);

        // 길: 양쪽을 수도원 길로 막으면 3장 3점. 놓은 말이 있으면 같은 길에 또 놓을 수 없다
        (s.Turn, s.Current) = (1, Kind("A"));
        Assert.Null(game.Act(s, 1, Do(new { type = "place", x = 1, y = 0, rot = 1 }), ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "follower", feature = 0 }), ctx));
        (s.Turn, s.Current) = (0, Kind("A"));
        Assert.Null(game.Act(s, 0, Do(new { type = "place", x = -1, y = 0, rot = 3 }), ctx));
        Assert.DoesNotContain(0, CastleRoads.FollowerSpots(s, 0));
        Assert.Null(game.Act(s, 0, Do(new { type = "skip" }), ctx));
        Assert.Equal(3, s.Scores[1]);
    }

    // ── 황야의 결투 ──

    private static (WildShootout Game, WildShootoutState S, GameContext Ctx) Shootout(params string[] characters)
    {
        var game = new WildShootout();
        var ctx = new GameContext(0, new Random(9));
        var s = (WildShootoutState)game.Start(Names(characters.Length), ctx);
        Role[] roles = [Role.Sheriff, Role.Outlaw, Role.Outlaw, Role.Renegade, Role.Deputy];
        for (var i = 0; i < characters.Length; i++)
            s.Gunmen[i] = new Gunman { Role = roles[i], Character = characters[i], Hp = 4, MaxHp = 4 };
        (s.Turn, s.Phase) = (0, "play");
        s.Deck = [.. Enumerable.Range(0, 80)];
        return (game, s, ctx);
    }

    private static int Card(WildShootoutState s, int seat, string kind)
    {
        var id = s.Deck.First(c => WildShootout.Cards[c].Kind == kind);
        s.Deck.Remove(id);
        s.Gunmen[seat].Hand.Add(id);
        return id;
    }

    [Fact]
    public void Shootout_checks_distance_misses_and_the_one_shot_limit()
    {
        var (game, s, ctx) = Shootout("medic", "medic", "medic", "medic");
        int shot = Card(s, 0, "fire"), second = Card(s, 0, "fire"), missed = Card(s, 1, "missed");
        Assert.Contains("멉니다", game.Act(s, 0, Do(new { type = "play", card = shot, target = 2 }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = shot, target = 1 }), ctx));
        Assert.Equal([1], game.Waiting(s));
        Assert.Null(game.Act(s, 1, Do(new { type = "respond", card = missed }), ctx));
        Assert.Equal(4, s.Gunmen[1].Hp);
        Assert.Contains("한 번", game.Act(s, 0, Do(new { type = "play", card = second, target = 1 }), ctx));

        var gun = Card(s, 0, "gun1");
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = gun }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = second, target = 1 }), ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "take" }), ctx));
        Assert.Equal(3, s.Gunmen[1].Hp);
    }

    [Fact]
    public void Shootout_duel_bounty_and_victory()
    {
        var (game, s, ctx) = Shootout("medic", "medic", "medic", "medic");
        s.Gunmen[1].Hp = s.Gunmen[2].Hp = s.Gunmen[3].Hp = 1;
        int duel = Card(s, 0, "duel"), mine = Card(s, 0, "fire"), theirs = Card(s, 1, "fire");
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = duel, target = 1 }), ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "respond", card = theirs }), ctx));
        Assert.Equal([0], game.Waiting(s));
        Assert.Null(game.Act(s, 0, Do(new { type = "respond", card = mine }), ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "take" }), ctx));
        Assert.False(s.Gunmen[1].Alive);
        Assert.Equal(3, s.Gunmen[0].Hand.Count);   // 무법자 현상금 세 장

        var gatling = Card(s, 0, "gatling");
        s.Gunmen[2].Hand.Clear();
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = gatling }), ctx));
        Assert.Null(game.Act(s, 2, Do(new { type = "take" }), ctx));
        Assert.Null(game.Act(s, 3, Do(new { type = "take" }), ctx));
        Assert.Equal([0], s.Result!.Winners);
    }

    [Fact]
    public void Shootout_hides_roles_and_hands_of_others()
    {
        var (game, s, _) = Shootout("medic", "medic", "medic", "medic");
        Card(s, 1, "gatling");
        var view = JsonSerializer.SerializeToElement(game.View(s, 2));
        Assert.Equal("Sheriff", view.GetProperty("players")[0].GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("players")[1].GetProperty("role").ValueKind);
        Assert.Equal("Outlaw", view.GetProperty("players")[2].GetProperty("role").GetString());
        Assert.DoesNotContain("gatling", view.GetRawText());
    }

    // ── 실시간 ──

    [Fact]
    public void Bell_goes_to_the_first_ringer_and_the_late_one_is_not_punished()
    {
        var game = new FruitBell();
        var s = (FruitBellState)game.Start(Names(3), new GameContext(0, new Random(1)));
        s.Piles = [[02], [03], [12]];
        s.Decks = [[1, 1], [1, 1], [1, 1]];
        s.Turn = 0;
        Assert.Null(game.Act(s, 2, Do(new { type = "ring" }), new GameContext(5000, new Random(1))));
        Assert.Contains("늦었", game.Act(s, 1, Do(new { type = "ring" }), new GameContext(5010, new Random(1))));
        Assert.Equal((5, 2, 2), (s.Decks[2].Count, s.Decks[1].Count, s.Turn));

        // 다섯이 아니면 한 장씩 나눠 준다
        Assert.Null(game.Act(s, 1, Do(new { type = "ring" }), new GameContext(9000, new Random(1))));
        Assert.Equal((3, 0, 6), (s.Decks[0].Count, s.Decks[1].Count, s.Decks[2].Count));
    }

    [Fact]
    public void Plane_is_deflected_only_in_front_of_the_player_and_otherwise_takes_a_coin()
    {
        var game = new PlaneSpin();
        var s = (PlaneSpinState)game.Start(Names(2), new GameContext(0, new Random(1)));
        (s.A0, s.T0, s.Speed, s.AirFrom, s.AirTo, s.Done) = (300, 10_000, 0.1, 0, 0, 10_000);   // 600ms 뒤 0번 앞, 780ms 뒤 코인
        Assert.Null(game.Act(s, 1, Do(new { type = "tap", at = 10_100 }), new GameContext(10_100, new Random(1))));
        Assert.Equal(-1, s.LastHit);

        var hit = (PlaneSpinState)game.Load(game.Save(s));
        Assert.Null(game.Act(hit, 0, Do(new { type = "tap", at = 10_600 }), new GameContext(10_640, new Random(1))));
        Assert.Equal((0, 100), (hit.LastHit, hit.LastQuality));
        game.Tick(hit, new GameContext(11_000, new Random(1)));
        Assert.Equal(3, hit.Coins[0]);

        game.Tick(s, new GameContext(10_900, new Random(1)));
        Assert.Equal(3, s.Coins[0]);   // 늦게 도착할 수 있는 채를 기다리는 동안
        game.Tick(s, new GameContext(10_970, new Random(1)));
        Assert.Equal(2, s.Coins[0]);
    }

    [Fact]
    public void Bug_never_crosses_cutlery_and_every_trap_stays_reachable()
    {
        var game = new BugChase();
        var rng = new Random(4);
        var s = (BugChaseState)game.Start(Names(4), new GameContext(0, rng));
        Assert.Equal(24, s.Pieces.Length);
        for (var i = 0; i < 200; i++)
        {
            foreach (var p in s.Pieces) p.Vertical = rng.Next(2) == 0;
            Assert.False(BugChase.Blocked(s, 0, 0, 0, 1) && BugChase.Blocked(s, 0, 0, 1, 0));
            Assert.False(BugChase.Blocked(s, 7, 7, 0, -1) && BugChase.Blocked(s, 7, 7, -1, 0));
            Assert.False(BugChase.Blocked(s, 0, 7, 0, -1) && BugChase.Blocked(s, 0, 7, 1, 0));
            Assert.False(BugChase.Blocked(s, 7, 0, 0, 1) && BugChase.Blocked(s, 7, 0, -1, 0));
        }

        s.Die = 0;
        var wrong = Array.FindIndex(s.Pieces, p => p.Kind == 1);
        Assert.NotNull(game.Act(s, s.Turn, Do(new { type = "rotate", piece = wrong }), new GameContext(10, rng)));
        Assert.Null(game.Act(s, s.Turn, Do(new { type = "rotate", piece = Array.FindIndex(s.Pieces, p => p.Kind == 0) }), new GameContext(10, rng)));
    }

    // ── 뽑기 ──

    [Fact]
    public void Pinball_gives_every_name_the_same_chance_and_shows_the_same_run_to_everyone()
    {
        var game = new PinballDraw();
        var firsts = new int[4];
        var rng = new Random(5);
        var longest = 0;
        for (var round = 0; round < 160; round++)
        {
            var ctx = new GameContext(1000, rng);
            var s = (PinballDrawState)game.Start(["혼자"], ctx);
            Assert.Null(game.Act(s, 0, Do(new { type = "start", names = new[] { "가", "나", "다", "라" }, count = 1, last = false, prize = "커피 사기" }), ctx));
            firsts[s.Order[0]]++;
            longest = Math.Max(longest, s.Arrivals.Max());
            Assert.Equal(s.Order, Enumerable.Range(0, 4).OrderBy(i => s.Arrivals[i]));
            Assert.All(s.Paths, p => Assert.True(p[^1] >= s.Course!.Height * 10 && p.Where((_, i) => i % 2 == 0).All(x => x is >= 0 and <= 1000)));
        }

        Assert.All(firsts, n => Assert.InRange(n, 18, 62));   // 40 ± 4σ
        Assert.InRange(longest, 5000, 32_000);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(10, false)]
    public void Pinball_keeps_turning_the_race_around_until_the_end(int balls, bool last)
    {
        var game = new PinballDraw();
        var rng = new Random(11);
        var (changes, late, favourite) = (new List<int>(), 0, 0);
        const int rounds = 24;
        for (var round = 0; round < rounds; round++)
        {
            var ctx = new GameContext(1000, rng);
            var s = (PinballDrawState)game.Start(["혼자"], ctx);
            Assert.Null(game.Act(s, 0, Do(new { type = "start", names = Enumerable.Range(0, balls).Select(i => $"공{i}"), count = 1, last }), ctx));
            changes.Add(s.Changes.Length);
            if (s.Changes.Any(c => c[0] > s.DoorAt)) late++;
            var frame = s.DoorAt / PinballDraw.FrameMs;
            var ahead = Enumerable.Range(0, balls).MaxBy(e => s.Paths[e][frame * 2 + 1] * (last ? -1 : 1));
            var picked = last ? s.Order[^1] : s.Order[0];
            if (ahead == picked) favourite++;
            Assert.True(s.Changes.Length == 0 || s.Changes[^1][1] == picked);
            Assert.InRange(s.Arrivals[last ? s.Order[^2] : s.Order[0]], s.Slow[0], s.Slow[1]);
        }

        Assert.True(changes.Order().ElementAt(rounds / 2) >= 6);
        Assert.True(late >= rounds * 0.8);
        Assert.True(favourite <= rounds * 0.75);   // 문 앞의 선두가 그대로 뽑히는 판이 흔하지 않다
    }

    [Fact]
    public void Pinball_can_pick_the_last_balls_and_announces_only_when_they_have_landed()
    {
        var game = new PinballDraw();
        var ctx = new GameContext(1000, new Random(2));
        var s = (PinballDrawState)game.Start(Names(3), ctx);
        Assert.Contains("준비하고", game.Act(s, 1, Do(new { type = "start", names = Names(3), count = 1 }), ctx));
        Assert.Contains("두 번", game.Act(s, 0, Do(new { type = "start", names = new[] { "가", "가" }, count = 1 }), ctx));
        Assert.Contains("뽑을 수", game.Act(s, 0, Do(new { type = "start", names = Names(3), count = 3 }), ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "start", names = Names(3), count = 2, last = true }), ctx));
        var end = game.NextTick(s)!.Value;
        Assert.True(end > 1000 + PinballDraw.CountdownMs + s.Arrivals.Max());
        game.Tick(s, ctx with { Now = end - 1 });
        Assert.Null(s.Result);
        game.Tick(s, ctx with { Now = end });
        Assert.Equal(s.Order[1..].Order(), s.Result!.Winners);
    }

    [Fact]
    public void Ladder_matches_names_and_prizes_one_to_one_with_equal_chances()
    {
        var game = new LadderDraw();
        var rng = new Random(7);
        var hits = new int[4];
        for (var round = 0; round < 2000; round++)
        {
            var ctx = new GameContext(1000, rng);
            var s = (LadderDrawState)game.Start(["혼자"], ctx);
            Assert.Null(game.Act(s, 0, Do(new { type = "start", names = new[] { "가", "나", "다", "라" }, prizes = new[] { "청소", "a", "b", "c" } }), ctx));
            var ends = Enumerable.Range(0, 4).Select(e => LadderDraw.Path(s.Rungs, e)[^1][0]).ToList();
            Assert.Equal([0, 1, 2, 3], ends.Order());
            Assert.Equal(["a", "b", "c", "청소"], s.Prizes.Order(StringComparer.Ordinal));
            Assert.All(s.Rungs, a => Assert.DoesNotContain(s.Rungs, b => a[0] == b[0] && b[1] == a[1] + 1));
            hits[ends.FindIndex(c => s.Prizes[c] == "청소")]++;
        }

        Assert.All(hits, n => Assert.InRange(n, 420, 580));   // 500 ± 4σ
    }

    [Fact]
    public void Ladder_riders_start_themselves_and_the_rungs_stay_hidden_until_then()
    {
        var game = new LadderDraw();
        var ctx = new GameContext(1000, new Random(3));
        var s = (LadderDrawState)game.Start(Names(3), ctx);
        Assert.Null(game.Act(s, 0, Do(new { type = "start", names = Names(3), prizes = new[] { "당첨", "", "꽝" } }), ctx));
        Assert.Contains("\"rungs\":null", JsonSerializer.Serialize(game.View(s, 1)));
        Assert.Equal([0, 1, 2], game.Waiting(s));
        Assert.NotNull(game.Act(s, 1, Do(new { type = "go", entry = 2 }), ctx));
        Assert.NotNull(game.Act(s, 1, Do(new { type = "go" }), ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "go", entry = 1 }), ctx));
        Assert.NotNull(game.Act(s, 1, Do(new { type = "go", entry = 1 }), ctx));
        Assert.Equal([0, 2], game.Waiting(s));
        Assert.Null(game.Act(s, 0, Do(new { type = "go" }), ctx));
        Assert.Empty(game.Waiting(s));
        game.Tick(s, ctx with { Now = game.NextTick(s)!.Value });
        Assert.NotNull(s.Result);
    }
}
