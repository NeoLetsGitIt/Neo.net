using System.Text.Json;
using Neo.Board.Games;
using Neo.Board.Server;
using Neo.Client;

namespace Neo.Board.Tests;

/// <summary>요리 대전 (samples/Cook 의 대전, 판정은 서버): 화면의 규칙과 같은가, 없는 것을 냈다고 할 수 없는가, 언제 이기는가.</summary>
public class CookDuelTests
{
    private const long T0 = 1_000_000;
    private static readonly CookDuel Game = new();

    private static GameAction Do(object action) => new(JsonSerializer.SerializeToElement(action));

    private static CookDuelState Start(int seed = 1) => (CookDuelState)Game.Start(["가람", "나래"], new GameContext(T0, new Random(seed)));

    private static GameContext At(long ms) => new(T0 + ms, new Random(5));

    private static string Board(CookItem?[] cells) => string.Join(',', cells.Select(c => c?.Key ?? ""));

    private static CookItem? Item(string key, int id) => key == "" ? null : new CookItem(id, key[..^1], key[^1] - '0');

    private sealed record Moves(Dictionary<string, int> Worths, string Start, List<Step> Steps);
    private sealed record Step(string Board, int? At, int? Give, int? From, int? To, int[]? Layout);

    /// <summary>cook-moves.json 은 화면의 규칙(game.ts)이 둔 판이다. 같은 순서로 두면 걸음마다 같은 판이어야 한다.</summary>
    [Fact]
    public void Moves_give_the_same_board_as_the_web_rules()
    {
        var moves = JsonSerializer.Deserialize<Moves>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cook-moves.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(moves.Worths, CookDuel.Dishes);
        var id = 1000;   // 꺼낸 것의 번호(1부터)와 겹치지 않게
        var s = Start();
        s.Boards[0] = [.. moves.Start.Split(',').Select(k => Item(k, id++))];
        foreach (var step in moves.Steps)
        {
            var cells = s.Boards[0];
            if (step.Give is { } give)
            {
                // 이번에 나올 재료를 정해 두고 꺼낸다
                var tool = cells[step.At!.Value]!.Kind;
                s.Luck[tool].Add(give);
                Assert.Null(Game.Act(s, 0, Do(new { type = "pull", at = step.At }), At(6000)));
            }
            else if (step.Layout is { } layout) Assert.Null(Game.Act(s, 0, Do(new { type = "arrange", layout = layout.Select(from => from < 0 ? 0 : cells[from]!.Id).ToArray() }), At(6000)));
            else if (step.At is { } at) Assert.Null(Game.Act(s, 0, Do(new { type = "clear", at, item = cells[at]!.Id }), At(6000)));
            else Assert.Null(Game.Act(s, 0, Do(new { type = "drop", from = step.From, to = step.To, item = cells[step.From!.Value]!.Id, onto = cells[step.To!.Value]?.Id ?? 0 }), At(6000)));
            Assert.Equal(step.Board, Board(s.Boards[0]));
        }

        Assert.Equal(s.Boards[0].Count(c => c is not null), s.Boards[0].OfType<CookItem>().Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void Both_start_from_the_same_board_and_get_the_same_ingredients()
    {
        var s = Start(3);
        Assert.Equal(Board(s.Boards[0]), Board(s.Boards[1]));
        Assert.Equal(["sack1", "basket1", "fridge1", "cooler1", "barista1", "blender1"], s.Boards[0].OfType<CookItem>().Select(c => c.Key));
        Assert.Equal("아직 시작하지 않았어요.", Game.Act(s, 0, Do(new { type = "pull", at = 8 }), At(CookDuel.CountdownMs - 1)));

        // 한 사람이 다른 도구를 섞어 눌러도 도구마다 나오는 차례는 같다
        foreach (var at in new[] { 8, 12, 8, 36, 8 }) Assert.Null(Game.Act(s, 0, Do(new { type = "pull", at }), At(6000)));
        foreach (var at in new[] { 8, 8, 8, 36, 12 }) Assert.Null(Game.Act(s, 1, Do(new { type = "pull", at }), At(7000)));
        Assert.Equal(s.Boards[0].OfType<CookItem>().Select(c => c.Key).Order(), s.Boards[1].OfType<CookItem>().Select(c => c.Key).Order());
    }

    [Fact]
    public void The_server_refuses_what_the_board_does_not_have()
    {
        var s = Start();
        var before = Game.Save(s);
        object[] cheats =
        [
            new { type = "serve", order = s.Orders[0].Id }, new { type = "serve", order = 99 }, new { type = "pull", at = 0 }, new { type = "pull", at = 49 }, new { type = "pull" },
            new { type = "drop", from = 0, to = 1, item = 0, onto = 0 }, new { type = "drop", from = 8, to = 8, item = -1, onto = -1 }, new { type = "drop", from = 8, to = 9, item = 5, onto = 0 },
            new { type = "drop", from = 8, to = 9, item = -1, onto = 5 }, new { type = "clear", at = 8, item = -1 }, new { type = "clear", at = 9, item = 0 }, new { type = "give", item = "wheat6" }, new { type = "arrange" }, new { type = "arrange", layout = new[] { -1 } },
        ];
        foreach (var cheat in cheats) Assert.NotNull(Game.Act(s, 1, Do(cheat), At(6000)));
        Assert.Equal(before, Game.Save(s));
    }

    private static string? Serve(CookDuelState s, int seat, int slot, long ms)
    {
        s.Boards[seat][0] = Item(s.Orders[slot].Wants[0], 500 + (int)ms);
        return Game.Act(s, seat, Do(new { type = "serve", order = s.Orders[slot].Id, n = 1 }), At(ms));
    }

    [Fact]
    public void First_to_serve_scores_and_five_points_win()
    {
        var s = Start();
        var first = s.Orders[0];
        s.Boards[1][0] = Item(first.Wants[0], 77);
        Assert.Null(Serve(s, 0, 0, 6000));
        Assert.Equal([1, 0], s.Scores);
        Assert.Null(s.Boards[0][0]);
        Assert.Equal((0, first), (s.LastSeat, s.LastOrder));
        Assert.Equal(CookDuel.Rules.Duel.OrderSlots, s.Orders.Select(o => o.Wants[0]).Distinct().Count());
        Assert.DoesNotContain(first, s.Orders);

        // 같은 요리를 들고 있던 상대는 늦었고, 요리는 그대로 남는다
        Assert.Equal("한발 늦었어요!", Game.Act(s, 1, Do(new { type = "serve", order = first.Id }), At(6001)));
        Assert.NotNull(s.Boards[1][0]);

        for (var i = 0; i < 40; i++)
        {
            // 누가 이미 만들어 둔 요리는 시키지 않는다
            Assert.DoesNotContain(s.Orders.Last().Wants[0], s.Boards[1].OfType<CookItem>().Select(c => c.Key));
            if (s.Result is not null) break;
            Assert.Null(Serve(s, 0, i % 2, 7000 + i));
        }

        Assert.Equal([5, 0], s.Result!.Scores);
        Assert.Equal([0], s.Result.Winners);
        Assert.Equal("goal", s.Ending);
    }

    [Fact]
    public void A_long_disconnect_loses_but_coming_back_in_time_does_not()
    {
        var s = Start();
        var deadline = s.Deadline!.Value;
        Assert.Equal(T0 + CookDuel.CountdownMs + 600_000, deadline);
        s.Away[1] = true;
        Game.Tick(s, At(10_000));
        Assert.Equal(T0 + 10_000 + CookDuel.GoneMs, Game.NextTick(s));

        // 돌아왔다
        s.Away[1] = false;
        Game.Tick(s, At(20_000));
        Assert.Equal(0, s.LoseAt[1]);
        Assert.Equal(deadline, Game.NextTick(s));

        s.Away[1] = true;
        Game.Tick(s, At(30_000));
        Game.Tick(s, At(30_000 + CookDuel.GoneMs));
        Assert.Equal([0], s.Result!.Winners);
        Assert.Equal("gone", s.Ending);

        // 시간이 다 되면 점수로. 같으면 비긴다
        s = Start();
        Game.Tick(s, new GameContext(deadline, new Random(1)));
        Assert.Equal([0, 1], s.Result!.Winners);
        Assert.Equal("time", s.Ending);
        Assert.Null(Game.NextTick(s));
        Assert.Equal(Game.Save(s), Game.Save(Game.Load(Game.Save(s))));
    }

}

/// <summary>난입에서 한 판 더까지, 서버를 띄워서.</summary>
[Collection(BoardHost.Collection)]
public class CookDuelServerTests
{
    private const string Rooms = BoardRoutes.Rooms + "?game=" + CookDuel.Id;

    private static async Task<List<RoomSummaryDto>> ListAsync(Guest guest) => (await guest.Neo.GetAsync<List<RoomSummaryDto>>(Rooms)).Value;

    private static Task<JsonElement> ResumeAsync(Guest guest, string game = CookDuel.Id) => guest.Hub.InvokeAsync<JsonElement>(BoardRoutes.HubResumeIn, game);

    private static string Text(ApiResult<JsonElement> room, string name) => room.Value.GetProperty(name).GetString()!;

    [Fact]
    public async Task Breaking_in_starts_at_once_and_both_can_ask_for_another_round()
    {
        await using var host = new BoardHost();
        await using var a = await Guest.JoinAsync(host, "가람");
        await using var b = await Guest.JoinAsync(host, "나래");
        await using var c = await Guest.JoinAsync(host, "다솜");
        var room = Text(await a.CreateAsync(CookDuel.Id, RoomMode.Password, 2, "1234"), "id");
        var own = Text(await b.CreateAsync(CookDuel.Id, RoomMode.Public, 2), "id");

        // 보드게임의 목록 · 세션 화면에는 없다
        Assert.Empty((await c.Neo.GetAsync<List<RoomSummaryDto>>(BoardRoutes.Rooms)).Value);
        Assert.DoesNotContain((await c.Neo.GetAsync<List<GameInfo>>(BoardRoutes.Games)).Value, g => g.Id == CookDuel.Id);
        Assert.Equal(JsonValueKind.Null, (await a.Hub.InvokeAsync<JsonElement>("Resume")).ValueKind);
        Assert.Equal(room, (await ResumeAsync(a)).GetProperty("id").GetString());

        // 난입을 기다리던 사람도 다른 사람에게 난입할 수 있다. 비밀번호가 틀리면 자기 자리는 그대로다
        Assert.True((await ListAsync(b)).Single(r => r.Id == room).CanJoin);
        Assert.Equal("board.wrong_password", (await b.EnterAsync(room, "0000")).Error!.Code);
        Assert.Equal(own, (await ResumeAsync(b)).GetProperty("id").GetString());
        var joined = await b.EnterAsync(room, "1234");
        Assert.Equal(RoomStatus.Playing, Text(joined, "status"));
        Assert.Equal(1, joined.Value.GetProperty("you").GetInt32());
        var listed = Assert.Single(await ListAsync(c));
        Assert.Equal((room, false, "이미 시작한 게임입니다."), (listed.Id, listed.CanJoin, listed.Reason));

        // 나가면 상대가 이긴다. 진 사람은 다른 세션에 갈 수 있고, 남은 사람은 한 판 더 할 수 없다
        Assert.True((await b.PostAsync(room, "leave")).IsSuccess);
        var play = (await ResumeAsync(a)).GetProperty("play");
        Assert.Equal(0, play.GetProperty("result").GetProperty("winners")[0].GetInt32());
        Assert.Equal("left", play.GetProperty("view").GetProperty("ending").GetString());
        Assert.Equal("board.player_left", (await a.PostAsync(room, "again")).Error!.Code);
        Assert.True((await a.PostAsync(room, "leave")).IsSuccess);
        Assert.Empty(await ListAsync(c));
    }

    [Fact]
    public async Task Another_round_starts_when_both_agree()
    {
        await using var host = new BoardHost();
        await using var a = await Guest.JoinAsync(host, "가람");
        await using var b = await Guest.JoinAsync(host, "나래");
        var id = Text(await a.CreateAsync(CookDuel.Id, RoomMode.Public, 2), "id");
        Assert.True((await b.EnterAsync(id)).IsSuccess);
        Assert.Equal("board.not_finished", (await a.PostAsync(id, "again")).Error!.Code);

        // 판을 끝낸다 (5점까지 요리하는 대신 시간이 다 된 것으로)
        var manager = (RoomManager)host.Services.GetService(typeof(RoomManager))!;
        var room = manager.Find(id)!;
        lock (room.Gate)
        {
            room.State!.Finish([5, 2], [0]);
            manager.Changed(room);
        }

        Assert.True((await b.PostAsync(id, "again")).IsSuccess);
        var waiting = await ResumeAsync(a);
        Assert.Equal(RoomStatus.Finished, waiting.GetProperty("status").GetString());
        Assert.True(waiting.GetProperty("players")[1].GetProperty("again").GetBoolean());
        Assert.True((await a.PostAsync(id, "again")).IsSuccess);
        var next = await ResumeAsync(a);
        Assert.Equal(RoomStatus.Playing, next.GetProperty("status").GetString());
        Assert.False(next.GetProperty("players")[1].GetProperty("again").GetBoolean());
        Assert.Equal(0, next.GetProperty("play").GetProperty("view").GetProperty("scores")[0].GetInt32());
    }
}
