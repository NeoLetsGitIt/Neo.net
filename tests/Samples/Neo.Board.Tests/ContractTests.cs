using System.Text.Json;
using System.Text.Json.Serialization;
using Neo.Board.Games;
using Neo.Board.Server;
using Godot = NeoBoard;

namespace Neo.Board.Tests;

/// <summary>
/// 통신 형식을 세 곳에 따로 적어 둔다: 서버(BoardContracts.cs · 게임마다의 Show), Godot(godot/BoardContracts.cs), 웹(types.ts · games/*.tsx).
/// 서버가 실제로 보내는 JSON 에 두 클라이언트가 읽는 필드가 모두 그 모양으로 있는지 본다.
/// </summary>
public class ContractTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>빠진 필드 · null 이 올 수 없는 곳의 null 을 오류로.</summary>
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    private static readonly string WebSource = Path.Combine(Root(), "clients/apps/board-web/src");

    public static TheoryData<string> Games() => [.. GameCatalog.All.Select(g => g.Info.Id)];

    [Theory, MemberData(nameof(Games))]
    public void Clients_can_read_every_view_the_server_sends(string id)
    {
        var game = GameCatalog.Find(id)!;
        var name = string.Concat(id.Split('-').Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        var godot = typeof(Godot.BoardJsonContext).Assembly.GetType($"NeoBoard.{name}State", throwOnError: true)!;
        var web = new TsShape(Path.Combine(WebSource, "games/DrawSetup.tsx"), Path.Combine(WebSource, $"games/{name}.tsx"));

        for (var seed = 0; seed < 6; seed++)
        {
            var players = seed % 2 == 0 ? game.Info.MaxPlayers : game.Info.MinPlayers;
            var rng = new Random(seed);
            var now = 1_000_000L;
            var s = game.Start([.. Enumerable.Range(0, players).Select(i => "P" + i)], new GameContext(now, rng));
            Array.Fill(s.Away, true);
            for (var step = 0; ; step++)
            {
                if (step % 7 == 0 || s.Result is not null)
                    for (var seat = 0; seat < players; seat++)
                    {
                        var view = JsonSerializer.SerializeToElement(game.View(s, seat), Web);
                        Assert.Null(web.Mismatch(view, "View"));
                        Assert.NotNull(view.Deserialize(godot, Strict));
                    }

                if (s.Result is not null) break;
                now = Math.Max(now + 1, game.NextTick(s)!.Value);
                game.Tick(s, new GameContext(now, rng));
            }
        }
    }

    /// <summary>자기 화면이 따로 있는 요리 대전 (clients/apps/cook-web/src/versus).</summary>
    [Fact]
    public void The_cook_web_can_read_what_the_duel_sends()
    {
        var source = Path.Combine(Root(), "clients/apps/cook-web/src");
        var names = Path.GetTempFileName();
        File.WriteAllText(names, "export type Kind = string;\n");   // 재료 이름은 규칙(game.ts)에서 계산하는 타입이라 여기서는 글자로 본다
        var web = new TsShape(Path.Combine(source, "game.ts"), Path.Combine(source, "versus/view.ts"), Path.Combine(source, "versus/session.ts"), names);
        File.Delete(names);

        var game = new CookDuel();
        var s = (CookDuelState)game.Start(["가람", "나래"], new GameContext(1, new Random(1)));
        s.LastOrder = s.Orders[0];
        foreach (var ending in new[] { null, "goal", "time", "left", "gone" })
        {
            s.Ending = ending;
            var room = new RoomDto("r", 1, game.Info, "", RoomMode.Password, RoomStatus.Playing, 2, "u1", 1, [new("u1", "가람", true, false, false), new("u2", "나래", true, false, false, true)], [],
                new PlayDto([], s.Deadline, 5, [], ending is null ? null : new([1, 0], [0]), game.View(s, 1)));
            Assert.Null(web.Mismatch(JsonSerializer.SerializeToElement(room, Web), "Room"));
        }

        Assert.Null(web.Mismatch(JsonSerializer.SerializeToElement(new RoomSummaryDto("r", game.Info.Id, "", "", RoomMode.Public, RoomStatus.Waiting, "가람", 1, 2, false, true, null), Web), "Rival"));
        Assert.Null(web.Mismatch(JsonSerializer.SerializeToElement(new RecordDto(1, 2, 3), Web), "Score"));
    }

    [Fact]
    public void Clients_can_read_the_lobby_and_room_messages()
    {
        var game = GameCatalog.All[0].Info;
        var waiting = new RoomDto("r", 1, game, "방", RoomMode.Invite, RoomStatus.Waiting, 4, "u1", 0, [new("u1", "가람", true, false, false)], ["나래"], null);
        var play = new PlayDto([0], null, 5, ["시작"], null, new { turn = 0 });

        Reads<Godot.Profile>(new ProfileDto("u1", null));
        Reads<Godot.GameInfo>(game, "GameInfo");
        Reads<Godot.RoomSummary>(new RoomSummaryDto("r", game.Id, game.Name, "방", RoomMode.Public, RoomStatus.Playing, "가람", 1, 4, false, false, "시작함"), "RoomSummary");
        Reads<Godot.RoomSummary>(new RoomSummaryDto("r", game.Id, game.Name, "방", RoomMode.Password, RoomStatus.Finished, "가람", 1, 4, false, true, null), "RoomSummary");
        Reads<Godot.Room>(waiting, "Room");
        Reads<Godot.Room>(waiting with { Play = play }, "Room");
        Reads<Godot.Room>(waiting with { Play = play with { Deadline = 9, Result = new([1, 2], [1]) } }, "Room");
        Reads<Godot.Invite>(new InviteDto("r", "방", game.Name, "가람"), "Invite");
        Reads<Godot.RoomClosed>(new RoomClosedDto("r", "닫힘"));
        Reads<Godot.ActResult>(new ActResult(null));
    }

    [Fact]
    public void The_server_can_read_what_the_godot_client_sends()
    {
        Sends<SetHandleRequest>(new Godot.SetHandle("가람"));
        Sends<CreateRoomRequest>(new Godot.CreateRoom("tile-rummy", null, RoomMode.Invite, 2, null, ["나래"]));
        Sends<JoinRoomRequest>(new Godot.JoinRoom(null));
        Sends<HandleRequest>(new Godot.HandleRequest("나래"));
    }

    [Fact]
    public void A_missing_or_changed_field_is_reported()
    {
        var web = new TsShape(Path.Combine(WebSource, "types.ts"));

        Assert.Contains("you: 서버가 보내지 않는다", web.Mismatch(JsonSerializer.SerializeToElement(new { id = "r", seq = 1, game = GameCatalog.All[0].Info, title = "", mode = "public", status = "waiting", capacity = 2, hostId = "u" }, Web), "Room"));
        Assert.Contains("Invite.from", web.Mismatch(JsonSerializer.SerializeToElement(new { id = "r", title = "", gameName = "", from = 3 }), "Invite"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Godot.Invite>("""{"id":"r","title":"","gameName":""}""", Strict));
    }

    private static void Reads<TGodot>(object sent, string? web = null)
    {
        var json = JsonSerializer.SerializeToElement(sent, sent.GetType(), Web);
        Assert.NotNull(json.Deserialize<TGodot>(Strict));
        if (web is not null) Assert.Null(new TsShape(Path.Combine(WebSource, "types.ts")).Mismatch(json, web));
    }

    private static void Sends<TServer>(object sent)
        => Assert.NotNull(JsonSerializer.SerializeToElement(sent, sent.GetType(), Web).Deserialize<TServer>(new JsonSerializerOptions(Strict) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }));

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(root.FullName, "clients/apps/board-web"))) root = root.Parent!;
        return root.FullName;
    }
}
