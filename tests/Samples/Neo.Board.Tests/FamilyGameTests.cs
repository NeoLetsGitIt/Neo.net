using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>주차장 탈출 · 세계 땅부자 · 섬마을 만들기 · 모퉁이 블록의 규칙별 사례.</summary>
public class FamilyGameTests
{
    /// <summary>정한 눈만 나오는 주사위.</summary>
    private sealed class Loaded(params int[] dice) : Random(1)
    {
        private int _at;
        public override int Next(int min, int max) => (min, max) == (1, 7) ? dice[_at++ % dice.Length] : base.Next(min, max);
    }

    private static readonly GameContext Ctx = new(1_000_000, new Random(7));

    private static GameAction Do(object action) => new(JsonSerializer.SerializeToElement(action));

    private static (IBoardGame Game, T State) Start<T>(string id, int players, int seed = 7) where T : GameState
    {
        var game = GameCatalog.Find(id)!;
        return (game, (T)game.Start([.. Enumerable.Range(0, players).Select(i => "P" + i)], Ctx with { Rng = new Random(seed) }));
    }

    private static JsonElement View(IBoardGame game, GameState s, int seat) => JsonSerializer.SerializeToElement(game.View(s, seat));

    // ── 주차장 탈출 ──

    [Fact]
    public void Parking_cars_slide_only_along_their_lane_and_never_through_others()
    {
        const string board = "B..C..B..C..AA.C..D..EEED.....D..FF.";
        Assert.Null(ParkingLot.Move(board, 0, 2));                  // 내 차는 C 에 막힌다
        Assert.Equal("B..C..B..C...AAC..D..EEED.....D..FF.", ParkingLot.Move(board, 0, 1));
        Assert.Null(ParkingLot.Move(board, 2, 1));                  // C 아래에는 E 가 있다
        Assert.Null(ParkingLot.Move(board, 9, 1));
        Assert.Null(ParkingLot.Move(board, 0, 0));
        Assert.Null(ParkingLot.Move(board, 0, -1));
    }

    [Fact]
    public void Parking_race_is_won_by_the_first_to_clear_every_stage()
    {
        var (game, s) = Start<ParkingEscapeState>("parking-escape", 2);
        Assert.NotNull(game.Act(s, 0, Do(new { type = "move", car = 0, by = 1 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "level", level = 0 }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "hint" }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "undo" }), Ctx));
        while (s.Result is null)
        {
            var next = ParkingLot.Next(s.Boards[0])!.Value;
            Assert.Null(game.Act(s, 0, Do(new { type = "move", car = next.Car, by = next.By }), Ctx));
        }

        Assert.Equal([0], s.Result.Winners);
        Assert.Equal([3, 0], s.Result.Scores);
        Assert.Equal(s.Best.Sum(), s.Total[0]);
        Assert.Equal(s.Puzzles[0], s.Boards[1]);
    }

    [Fact]
    public void Parking_moves_can_be_undone_and_reset()
    {
        var (game, s) = Start<ParkingEscapeState>("parking-escape", 1);
        game.Act(s, 0, Do(new { type = "level", level = 1 }), Ctx);
        Assert.Null(game.Act(s, 0, Do(new { type = "hint" }), Ctx));
        var one = s.Boards[0];
        Assert.Null(game.Act(s, 0, Do(new { type = "hint" }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "undo" }), Ctx));
        Assert.Equal((one, 1, 2), (s.Boards[0], s.Moves[0], s.Hints[0]));
        Assert.Null(game.Act(s, 0, Do(new { type = "reset" }), Ctx));
        Assert.Equal((s.Puzzles[0], 0), (s.Boards[0], s.Moves[0]));
    }

    // ── 세계 땅부자 ──

    private static (IBoardGame Game, WorldEstateState State) World(int players = 2)
    {
        var (game, s) = Start<WorldEstateState>("world-estate", players);
        s.Turn = 0;
        return (game, s);
    }

    private static string? Roll(IBoardGame game, GameState s, int seat, params int[] dice) => game.Act(s, seat, Do(new { type = "roll" }), Ctx with { Rng = new Loaded(dice) });

    [Fact]
    public void World_land_is_bought_and_visitors_pay_rent_that_doubles_for_a_whole_colour()
    {
        var (game, s) = World();
        Assert.Null(Roll(game, s, 0, 1, 3));                          // 방콕
        Assert.Equal("buy", s.Phase);
        Assert.Null(game.Act(s, 0, Do(new { type = "buy" }), Ctx));
        Assert.Equal((1420, 0, 1), (s.Money[0], s.Owner[4], s.Turn));
        Assert.Null(Roll(game, s, 1, 1, 3));
        Assert.Equal((1484, 1436), (s.Money[1], s.Money[0]));         // 80 의 20%
        Assert.Equal(0, s.Turn);

        s.Owner[1] = s.Owner[2] = 0;
        Assert.Equal(32, WorldEstate.Rent(s, 4));
        s.Level[4] = 3;
        Assert.Equal(320, WorldEstate.Rent(s, 4));
        s.Festival = 4;
        Assert.Equal(640, WorldEstate.Rent(s, 4));
    }

    [Fact]
    public void World_doubles_roll_again_and_three_in_a_row_go_to_the_fog()
    {
        var (game, s) = World();
        s.Owner[2] = s.Owner[4] = 1;
        Assert.Null(Roll(game, s, 0, 1, 1));
        Assert.Equal((0, "roll", 2), (s.Turn, s.Phase, s.At[0]));
        Assert.Null(Roll(game, s, 0, 1, 1));
        Assert.Null(Roll(game, s, 0, 1, 1));
        Assert.Equal((WorldEstate.FogTile, 2, 1), (s.At[0], s.Stuck[0], s.Turn));

        s.Turn = 0;
        Assert.Null(Roll(game, s, 0, 1, 2));
        Assert.Equal((WorldEstate.FogTile, 1, 1), (s.At[0], s.Stuck[0], s.Turn));
        s.Turn = 0;
        Assert.Null(game.Act(s, 0, Do(new { type = "fee" }), Ctx));
        Assert.Null(Roll(game, s, 0, 3, 4));
        Assert.Equal((14, 0), (s.At[0], s.Stuck[0]));
    }

    [Fact]
    public void World_debts_are_paid_by_selling_and_otherwise_end_in_bankruptcy()
    {
        var (game, s) = World();
        s.Owner[4] = 1;
        s.Level[4] = 3;                                               // 160
        s.Money[0] = 100;
        s.Owner[27] = s.Owner[1] = 0;
        Assert.Null(Roll(game, s, 0, 1, 3));
        Assert.Equal(("sell", 160), (s.Phase, s.Owed));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "sell", tile = 4 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "sell", tile = 1 }), Ctx));   // +30: 아직 모자란다
        Assert.Equal("sell", s.Phase);
        Assert.Null(game.Act(s, 0, Do(new { type = "sell", tile = 27 }), Ctx));  // +175
        Assert.Equal((145, 1660, 1, -1), (s.Money[0], s.Money[1], s.Turn, s.Owner[27]));

        (s.Turn, s.At[0], s.Money[0]) = (0, 0, 10);
        Assert.Null(Roll(game, s, 0, 1, 3));
        Assert.True(s.Out[0]);
        Assert.Equal([1], s.Result!.Winners);
        Assert.Equal(1670, s.Money[1]);
    }

    [Fact]
    public void World_charter_flight_waits_a_turn_and_then_goes_anywhere_with_salary_past_the_start()
    {
        var (game, s) = World();
        s.At[0] = 14;
        Assert.Null(Roll(game, s, 0, 3, 4));
        Assert.Equal((21, 1), (s.At[0], s.Turn));
        Assert.Null(Roll(game, s, 1, 3, 4));
        Assert.Equal("fly", s.Phase);
        Assert.NotNull(game.Act(s, 0, Do(new { type = "fly", tile = 21 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "fly", tile = 4 }), Ctx));
        Assert.Equal((4, 1700, "buy"), (s.At[0], s.Money[0], s.Phase));
    }

    // ── 섬마을 만들기 ──

    [Fact]
    public void Island_map_has_the_right_shape()
    {
        Assert.Equal((19, 54, 72, 9), (IslandMap.Centers.Length, IslandMap.Corners.Length, IslandMap.Edges.Length, IslandMap.PortEdges.Length));
        Assert.All(IslandMap.Near, n => Assert.InRange(n.Length, 2, 3));
        Assert.Equal(18, IslandMap.PortEdges.SelectMany(e => IslandMap.Edges[e]).Distinct().Count());   // 항구끼리 모퉁이를 나누지 않는다
    }

    /// <summary>처음 놓기를 마친 판. 자원은 모두 은행에 돌려 둔다.</summary>
    private static (IBoardGame Game, IslandVillageState State) Island(int players = 3)
    {
        var (game, s) = Start<IslandVillageState>("island-village", players);
        for (var i = 0; i < 2 * players; i++)
        {
            Assert.Null(game.Act(s, s.Turn, Do(new { type = "village", at = IslandVillage.VillageSpots(s, s.Turn)[0] }), Ctx));
            Assert.Equal("path", s.Phase);
            Assert.Null(game.Act(s, s.Turn, Do(new { type = "road", at = IslandVillage.RoadSpots(s, s.Turn)[0] }), Ctx));
        }

        Assert.Equal(("roll", 0), (s.Phase, s.Turn));
        foreach (var hand in s.Hands) Array.Clear(hand);
        s.Bank = [19, 19, 19, 19, 19];
        return (game, s);
    }

    private static void Deal(IslandVillageState s, int seat, params int[] goods)
    {
        for (var r = 0; r < 5; r++)
        {
            s.Bank[r] += s.Hands[seat][r] - goods[r];
            s.Hands[seat][r] = goods[r];
        }
    }

    [Fact]
    public void Island_villages_keep_their_distance_and_the_second_one_brings_goods()
    {
        var (game, s) = Start<IslandVillageState>("island-village", 2);
        Assert.Null(game.Act(s, 0, Do(new { type = "village", at = 0 }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "road", at = IslandMap.Edges.Length - 1 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "road", at = IslandMap.EdgesAt[0][0] }), Ctx));
        Assert.Equal(1, s.Turn);
        Assert.Contains("떨어져야", game.Act(s, 1, Do(new { type = "village", at = IslandMap.Near[0][0] }), Ctx));
        var inland = Enumerable.Range(0, 54).First(c => IslandMap.Around.Count(a => a.Contains(c)) == 3 && IslandVillage.VillageSpots(s, 1).Contains(c));
        Assert.Null(game.Act(s, 1, Do(new { type = "village", at = inland }), Ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "road", at = IslandMap.EdgesAt[inland][0] }), Ctx));
        Assert.Equal((1, 0), (s.Turn, s.Hands[1].Sum()));             // 마지막 사람은 이어서 둘째를 놓는다
        var second = Enumerable.Range(0, 54).First(c => IslandMap.Around.Count(a => a.Contains(c)) == 3 && IslandVillage.VillageSpots(s, 1).Contains(c));
        Assert.Null(game.Act(s, 1, Do(new { type = "village", at = second }), Ctx));
        Assert.Equal(Enumerable.Range(0, 19).Count(h => s.Land[h] >= 0 && IslandMap.Around[h].Contains(second)), s.Hands[1].Sum());
    }

    [Fact]
    public void Island_rolls_pay_the_villages_around_except_where_the_raccoon_sits()
    {
        var (game, s) = Island();
        var land = Enumerable.Range(0, 19).First(h => s.Number[h] is > 2 and < 12 && h != s.Raccoon && IslandMap.Around[h].Any(c => s.Owner[c] >= 0));
        var (sum, owner) = (s.Number[land], s.Owner[IslandMap.Around[land].First(c => s.Owner[c] >= 0)]);
        s.Raccoon = land;
        var twin = Enumerable.Range(0, 19).Where(h => h != land && s.Number[h] == sum).Sum(h => IslandMap.Around[h].Count(c => s.Owner[c] >= 0));
        int[] dice = [Math.Max(1, sum - 6), sum - Math.Max(1, sum - 6)];
        Assert.Null(Roll(game, s, 0, dice));
        Assert.Equal(twin, s.Hands.Sum(h => h.Sum()));

        s.Raccoon = Array.IndexOf(s.Land, -1);
        (s.Phase, s.Turn) = ("roll", 0);
        Deal(s, owner, 0, 0, 0, 0, 0);
        Assert.Null(Roll(game, s, 0, dice));
        Assert.True(s.Hands[owner][s.Land[land]] > 0);
        Assert.Equal(95, s.Bank.Sum() + s.Hands.Sum(h => h.Sum()));
    }

    [Fact]
    public void Island_seven_makes_the_rich_discard_half_and_the_raccoon_steals()
    {
        var (game, s) = Island();
        Deal(s, 1, 5, 4, 0, 0, 0);
        Assert.Null(Roll(game, s, 0, 3, 4));
        Assert.Equal("discard", s.Phase);
        Assert.Equal([1], game.Waiting(s));
        Assert.NotNull(game.Act(s, 1, Do(new { type = "discard", cards = new[] { 3, 0, 0, 0, 0 } }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "raccoon", land = 0 }), Ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "discard", cards = new[] { 4, 0, 0, 0, 0 } }), Ctx));
        var land = Enumerable.Range(0, 19).First(h => h != s.Raccoon && IslandMap.Around[h].Any(c => s.Owner[c] == 1));
        Assert.Null(game.Act(s, 0, Do(new { type = "raccoon", land }), Ctx));
        Assert.Equal((1, 4, "main", land), (s.Hands[0].Sum(), s.Hands[1].Sum(), s.Phase, s.Raccoon));
    }

    [Fact]
    public void Island_offers_go_to_the_first_who_accepts_and_the_bank_takes_four()
    {
        var (game, s) = Island();
        s.Phase = "main";
        s.Ports = [-1, -1, -1, -1, -1, -1, -1, -1, -1];
        Deal(s, 0, 5, 0, 0, 0, 0);
        Deal(s, 1, 0, 1, 0, 0, 0);
        Assert.NotNull(game.Act(s, 0, Do(new { type = "offer", give = new[] { 1, 0, 0, 0, 0 }, get = new[] { 1, 0, 0, 0, 0 } }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "offer", give = new[] { 0, 1, 0, 0, 0 }, get = new[] { 1, 0, 0, 0, 0 } }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "offer", give = new[] { 1, 0, 0, 0, 0 }, get = new[] { 0, 1, 0, 0, 0 } }), Ctx));
        Assert.Equal([1, 2], game.Waiting(s));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "end" }), Ctx));
        Assert.Contains("모자랍니다", game.Act(s, 2, Do(new { type = "answer", yes = true }), Ctx));
        Assert.Null(game.Act(s, 2, Do(new { type = "answer", yes = false }), Ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "answer", yes = true }), Ctx));
        Assert.Equal([4, 1, 0, 0, 0], s.Hands[0]);
        Assert.Equal([1, 0, 0, 0, 0], s.Hands[1]);
        Assert.Null(s.Give);

        var rate = IslandVillage.Rates(s, 0)[0];
        Assert.Null(game.Act(s, 0, Do(new { type = "bank", give = 0, get = 4 }), Ctx));
        Assert.Equal((4 - rate, 1), (s.Hands[0][0], s.Hands[0][4]));
    }

    [Fact]
    public void Island_longest_road_is_cut_by_a_foreign_village()
    {
        var (_, s) = Start<IslandVillageState>("island-village", 2);
        var path = new List<int> { 0 };
        while (path.Count < 7) path.Add(IslandMap.Near[path[^1]].Where(n => !path.Contains(n)).MaxBy(n => IslandMap.Near[n].Count(m => !path.Contains(m))));
        for (var i = 0; i < 6; i++) s.Roads[Array.FindIndex(IslandMap.Edges, e => e.Contains(path[i]) && e.Contains(path[i + 1]))] = 0;
        Assert.Equal(6, IslandVillage.RoadLength(s, 0));
        (s.Owner[path[2]], s.Size[path[2]]) = (1, 1);
        Assert.Equal(4, IslandVillage.RoadLength(s, 0));
        s.Owner[path[2]] = 0;
        Assert.Equal(6, IslandVillage.RoadLength(s, 0));
    }

    [Fact]
    public void Island_cards_wait_a_turn_hidden_points_stay_hidden_and_ten_points_win()
    {
        var (game, s) = Island();
        s.Phase = "main";
        s.Deck = ["treasure", "gather"];
        Deal(s, 0, 0, 0, 2, 2, 2);
        Deal(s, 1, 0, 0, 0, 3, 0);
        Deal(s, 2, 0, 0, 0, 2, 0);
        Assert.Null(game.Act(s, 0, Do(new { type = "card" }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "play", card = "gather", kind = 3 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "card" }), Ctx));
        Assert.Equal(3, View(game, s, 0).GetProperty("scores")[0].GetInt32());
        Assert.Equal(2, View(game, s, 1).GetProperty("scores")[0].GetInt32());
        s.Bought = [];
        Assert.Null(game.Act(s, 0, Do(new { type = "play", card = "gather", kind = 3 }), Ctx));
        Assert.Equal(5, s.Hands[0][3]);

        s.Cards[0].AddRange(Enumerable.Repeat("treasure", 6));        // 마을 2 + 보물 7 = 9
        Deal(s, 0, 0, 0, 0, 2, 3);
        Assert.Null(game.Act(s, 0, Do(new { type = "town", at = Array.FindIndex(s.Owner, o => o == 0) }), Ctx));
        Assert.Equal([0], s.Result!.Winners);
        Assert.Equal(10, s.Result.Scores[0]);
    }

    // ── 모퉁이 블록 ──

    [Fact]
    public void Blocks_are_the_twenty_one_shapes_up_to_five_cells()
    {
        Assert.Equal([1, 1, 2, 5, 12], Enumerable.Range(1, 5).Select(n => BlockPieces.All.Count(p => p.Length == n)));
        Assert.Equal(91, BlockPieces.Shapes.Sum(s => s.Length));
    }

    [Fact]
    public void Blocks_start_on_the_mark_and_then_touch_only_at_corners()
    {
        var (game, s) = Start<CornerBlocksState>("corner-blocks", 4);
        s.Turn = 0;
        string? Put(int seat, params (int X, int Y)[] cells)
        {
            s.Turn = seat;
            return game.Act(s, seat, Do(new { type = "place", cells = cells.Select(c => c.Y * s.Size + c.X) }), Ctx);
        }

        Assert.Contains("시작 칸", Put(0, (1, 0), (2, 0)));
        Assert.Contains("남아 있지 않은", Put(0, (0, 0), (2, 0)));
        Assert.Null(Put(0, (0, 0), (1, 0)));
        Assert.Contains("변이 닿으면", Put(0, (2, 0)));
        Assert.Contains("모퉁이에 닿게", Put(0, (5, 5)));
        Assert.Contains("이미 조각이", Put(0, (1, 0)));
        Assert.Contains("남아 있지 않은", Put(0, (2, 1), (3, 1)));      // 두 칸짜리는 하나뿐이다
        Assert.Null(Put(0, (2, 1), (2, 2), (2, 3)));
        Assert.Equal(5, CornerBlocks.Score(s, 0));
        Assert.Equal(1, s.Turn);
        Assert.Contains(4 * 20 + 3, View(game, s, 0).GetProperty("corners").EnumerateArray().Select(c => c.GetInt32()).DefaultIfEmpty(4 * 20 + 3));
    }

    [Fact]
    public void Blocks_listed_as_playable_can_really_be_placed()
    {
        var (game, s) = Start<CornerBlocksState>("corner-blocks", 2);
        for (var turn = 0; turn < 12 && s.Result is null; turn++)
        {
            var view = View(game, s, s.Turn);
            var playable = view.GetProperty("playable").EnumerateArray().Select(p => p.GetInt32()).ToList();
            foreach (var piece in s.Left[s.Turn]) Assert.Equal(playable.Contains(piece), CornerBlocks.Spots(s, s.Turn, piece).Any());
            var cells = CornerBlocks.Spots(s, s.Turn, playable[^1]).First().Cells;
            Assert.Null(game.Act(s, s.Turn, Do(new { type = "place", cells }), Ctx));
        }
    }
}
