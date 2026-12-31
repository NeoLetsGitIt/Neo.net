using Neo.Board.Games;
using System.Security.Claims;
using System.Text.Json;
using Neo.Core.Results;
using Neo.Realtime;
using Neo.Web.Errors;

namespace Neo.Board.Server;

/// <summary>실시간 허브: 게임 행동과 접속 상태. 세션 알림은 사용자 단위로 보내므로 재접속해도 다시 구독할 것이 없다.</summary>
public sealed class BoardHub(RoomManager rooms, TimeProvider clock) : NeoHub
{
    public ActResult Act(string roomId, JsonElement action) => rooms.Act(UserId!, roomId, action);

    public long Now() => clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>접속한 직후 한 번: 참여 중인 세션 (없으면 null).</summary>
    public RoomDto? Resume() => rooms.Current(UserId!);

    /// <summary>자기 화면이 따로 있는 게임이 접속한 직후 한 번.</summary>
    public RoomDto? ResumeIn(string game) => rooms.Current(UserId!, game);

    protected override Task OnPresenceChangedAsync(string userId, bool online)
    {
        rooms.SetOnline(userId, online);
        return Task.CompletedTask;
    }
}

public static class BoardApi
{
    private const int MaxInvites = 20;

    public static IEndpointRouteBuilder MapBoardApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Board").RequireAuthorization();

        api.MapGet(BoardRoutes.Me, async (ClaimsPrincipal user, ProfileService profiles, CancellationToken ct)
            => new ProfileDto(Id(user), await profiles.HandleAsync(Id(user), ct))).WithName("Me");

        api.MapPut(BoardRoutes.Me, async (SetHandleRequest request, ClaimsPrincipal user, ProfileService profiles, HttpContext http, CancellationToken ct) =>
        {
            var result = await profiles.SetHandleAsync(Id(user), request.Handle, ct);
            return result.IsSuccess ? Results.Ok(new ProfileDto(Id(user), result.Value)) : NeoResults.Problem(result.Error, http);
        }).RequireRateLimiting("board-rooms").WithName("SetHandle").Produces<ProfileDto>();

        api.MapGet(BoardRoutes.Records, (string game, ClaimsPrincipal user, ProfileService profiles, CancellationToken ct)
            => profiles.RecordAsync(Id(user), game, ct)).WithName("Record");

        api.MapGet(BoardRoutes.Games, (BoardGames games) => games.Infos).WithName("Games");

        api.MapGet(BoardRoutes.Rules, () => GameGuide.All).WithName("Rules");

        api.MapGet(BoardRoutes.Rooms, (string? game, ClaimsPrincipal user, RoomLobby rooms) => rooms.List(Id(user), game)).WithName("Rooms");

        api.MapGet(BoardRoutes.Current, (ClaimsPrincipal user, RoomManager rooms, HttpContext http)
            => rooms.Current(Id(user)) is { } room ? Results.Ok(room) : NeoResults.Problem(Error.NotFound("board.no_room", BoardText.Get("room_server.no_session")), http))
            .WithName("CurrentRoom").Produces<RoomDto>();

        api.MapPost(BoardRoutes.Rooms, async (CreateRoomRequest request, ClaimsPrincipal user, RoomLobby rooms, ProfileService profiles, HttpContext http, CancellationToken ct) =>
        {
            if (await profiles.HandleAsync(Id(user), ct) is not { } name) return NeedHandle(http);
            var invites = new Dictionary<string, string>();
            if (request.Mode == RoomMode.Invite)
            {
                foreach (var handle in (request.Invites ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).Take(MaxInvites))
                {
                    if (await profiles.FindAsync(handle, ct) is not { } target) return NoUser(handle, http);
                    invites[target.UserId] = target.Handle;
                }
            }

            return Reply(rooms.Create(Id(user), name, request, invites), http);
        }).RequireRateLimiting("board-rooms").WithName("CreateRoom").Produces<RoomDto>();

        var room = api.MapGroup(BoardRoutes.Rooms + "/{id}").RequireRateLimiting("board-rooms");

        api.MapPost(BoardRoutes.Rooms + "/{id}/join", async (string id, JoinRoomRequest request, ClaimsPrincipal user, RoomLobby rooms, ProfileService profiles, HttpContext http, CancellationToken ct)
            => await profiles.HandleAsync(Id(user), ct) is { } name ? Reply(rooms.Join(Id(user), name, id, request.Password), http) : NeedHandle(http))
            .RequireRateLimiting("board-join").WithName("JoinRoom").Produces<RoomDto>();

        room.MapPost("leave", (string id, ClaimsPrincipal user, RoomLobby rooms, HttpContext http) => Reply(rooms.Leave(Id(user), id), http)).WithName("LeaveRoom");
        room.MapPost("start", (string id, ClaimsPrincipal user, RoomLobby rooms, HttpContext http) => Reply(rooms.Start(Id(user), id), http)).WithName("StartGame");
        room.MapPost("again", (string id, ClaimsPrincipal user, RoomLobby rooms, HttpContext http) => Reply(rooms.Again(Id(user), id), http)).WithName("PlayAgain");

        room.MapPost("kick", async (string id, HandleRequest request, ClaimsPrincipal user, RoomLobby rooms, ProfileService profiles, HttpContext http, CancellationToken ct)
            => await profiles.FindAsync(request.Handle, ct) is { } target ? Reply(rooms.Kick(Id(user), id, target.UserId), http) : NoUser(request.Handle, http)).WithName("KickPlayer");

        room.MapPost("invite", async (string id, HandleRequest request, ClaimsPrincipal user, RoomLobby rooms, ProfileService profiles, HttpContext http, CancellationToken ct) =>
        {
            if (await profiles.HandleAsync(Id(user), ct) is not { } name) return NeedHandle(http);
            return await profiles.FindAsync(request.Handle, ct) is { } target
                ? Reply(rooms.Invite(Id(user), name, id, target.UserId, target.Handle), http)
                : NoUser(request.Handle, http);
        }).WithName("InvitePlayer");

        return endpoints;
    }

    private static IResult Reply(Result<RoomDto> result, HttpContext http) => result.IsSuccess ? Results.Ok(result.Value) : NeoResults.Problem(result.Error, http);

    private static IResult Reply(Result result, HttpContext http) => result.IsSuccess ? Results.NoContent() : NeoResults.Problem(result.Error, http);

    private static IResult NeedHandle(HttpContext http) => NeoResults.Problem(Error.Conflict("board.no_handle", BoardText.Get("room_server.id_first")), http);

    private static IResult NoUser(string handle, HttpContext http) => NeoResults.Problem(Error.NotFound("board.no_user", BoardText.Get("room_server.id_unknown", handle)), http);

    private static string Id(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub")!;
}
