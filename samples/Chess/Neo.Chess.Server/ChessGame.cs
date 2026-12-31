using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Neo.Chess.Shared;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity;
using Neo.Realtime;
using Neo.Web.Errors;

namespace Neo.Chess.Server;

/// <summary>대국 한 판. 수 목록(UCI, 공백으로 구분)이 기준이고, 국면은 다시 두어 만든다. <see cref="Ply"/> 는 동시 수정 검사에도 쓴다.</summary>
public sealed class ChessGameRecord
{
    public string Id { get; set; } = "";

    /// <summary>방 코드 (빠른 대전의 공개 대기 방은 null).</summary>
    public string? Code { get; set; }

    public bool IsPublic { get; set; }
    public string? WhiteId { get; set; }
    public string? BlackId { get; set; }
    public string Status { get; set; } = ChessStatus.Waiting;
    public string Moves { get; set; } = "";
    public int Ply { get; set; }
    public string? Result { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public IReadOnlyList<string> MoveList => Moves.Length == 0 ? [] : Moves.Split(' ');

    public bool HasPlayer(string userId) => WhiteId == userId || BlackId == userId;
}

public sealed class ChessDbContext(DbContextOptions<ChessDbContext> options) : NeoIdentityDbContext<NeoUser>(options)
{
    public DbSet<ChessGameRecord> Games => Set<ChessGameRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ChessGameRecord>(game =>
        {
            game.ToTable("ChessGames");
            game.Property(g => g.Id).HasMaxLength(32);
            game.Property(g => g.Code).HasMaxLength(8);
            game.HasIndex(g => g.Code).IsUnique();
            game.HasIndex(g => new { g.Status, g.IsPublic, g.CreatedAtUtc });
            game.HasIndex(g => g.WhiteId);
            game.HasIndex(g => g.BlackId);
        });
    }
}

/// <summary>
/// 대국 규칙과 저장: 수 두기(합법성 · 차례 · 끝남 판정) · 기권 · 방 · 빠른 대전. REST 와 허브가 함께 쓴다.
/// 바뀌면 그 대국을 구독한 연결(허브 그룹)에 <see cref="ChessRoutes.GameUpdatedEvent"/> 로 알린다 — 서버가 여러 대면 SignalR Redis 백플레인으로.
/// </summary>
public sealed class ChessService(ChessDbContext db, IHubContext<ChessHub> hub, TimeProvider clock)
{
    private const string CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Group(string gameId) => "chess:" + gameId;

    public Task<ChessGameRecord?> FindAsync(string gameId, CancellationToken ct) => db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gameId, ct);

    /// <summary>내가 두고 있거나 기다리는 대국 (가장 최근).</summary>
    public Task<ChessGameRecord?> CurrentAsync(string userId, CancellationToken ct) => db.Games.AsNoTracking()
        .Where(g => (g.WhiteId == userId || g.BlackId == userId) && g.Status != ChessStatus.Finished)
        .OrderByDescending(g => g.CreatedAtUtc).FirstOrDefaultAsync(ct);

    public async Task<Result<ChessGameRecord>> CreateRoomAsync(string userId, bool isPublic, CancellationToken ct)
    {
        if (await CurrentAsync(userId, ct) is not null) return Error.Conflict(ChessRoutes.AlreadyPlaying, NeoText.Get("chess.already_playing"));
        var now = clock.GetUtcNow().UtcDateTime;
        var game = new ChessGameRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Code = isPublic ? null : NewCode(),
            IsPublic = isPublic,
            WhiteId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        db.Games.Add(game);
        await db.SaveChangesAsync(ct);
        return Result.Success(game);
    }

    public async Task<Result<ChessGameRecord>> JoinAsync(string userId, string code, CancellationToken ct)
    {
        var game = await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Code == code.ToUpperInvariant(), ct);
        if (game is null) return Error.NotFound(ChessRoutes.GameNotFound, NeoText.Get("chess.no_room"));
        return await TakeSeatAsync(userId, game, ct);
    }

    /// <summary>빠른 대전: 가장 오래 기다린 공개 방에 앉고, 없으면 공개 방을 만든다 (동시에 같은 방을 노리면 진 쪽이 다음 방으로).</summary>
    public async Task<Result<ChessGameRecord>> MatchAsync(string userId, CancellationToken ct)
    {
        if (await CurrentAsync(userId, ct) is { } current) return Result.Success(current);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var open = await db.Games.AsNoTracking()
                .Where(g => g.Status == ChessStatus.Waiting && g.IsPublic && g.WhiteId != userId)
                .OrderBy(g => g.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (open is null) return await CreateRoomAsync(userId, isPublic: true, ct);
            var seated = await TakeSeatAsync(userId, open, ct);
            if (seated.IsSuccess || seated.Error.Code != ChessRoutes.RoomFull) return seated;
        }

        return await CreateRoomAsync(userId, isPublic: true, ct);
    }

    public async Task<ChessMoveResult> MoveAsync(string userId, string gameId, string uci, int ply, CancellationToken ct)
    {
        var game = await FindAsync(gameId, ct);
        if (Check(game, userId) is { } error) return error;
        if (ply != game!.Ply) return Rejected(ChessRoutes.OutOfSync, game);

        var position = ChessGameReplay.Replay(game.MoveList)!;
        var mover = position.WhiteToMove ? game.WhiteId : game.BlackId;
        if (mover != userId) return Rejected(ChessRoutes.NotYourTurn, game);
        if (!ChessMove.TryParse(uci, out var move) || position.Play(move) is not { } next) return Rejected(ChessRoutes.IllegalMove, game);

        var (status, result, reason) = next.Outcome() switch
        {
            ChessOutcome.Checkmate => (ChessStatus.Finished, next.WhiteToMove ? "0-1" : "1-0", ChessEndReason.Checkmate),
            ChessOutcome.Stalemate => (ChessStatus.Finished, "1/2-1/2", ChessEndReason.Stalemate),
            ChessOutcome.FiftyMoves => (ChessStatus.Finished, "1/2-1/2", ChessEndReason.FiftyMoves),
            ChessOutcome.InsufficientMaterial => (ChessStatus.Finished, "1/2-1/2", ChessEndReason.InsufficientMaterial),
            _ => (ChessStatus.Playing, (string?)null, (string?)null),
        };
        var moves = game.Moves.Length == 0 ? move.Uci : game.Moves + " " + move.Uci;
        var now = clock.GetUtcNow().UtcDateTime;

        // 같은 수 번호에서 먼저 둔 쪽만 (두 서버 · 두 연결이 동시에 보내도 한 수)
        var saved = await db.Games.Where(g => g.Id == gameId && g.Ply == ply && g.Status == ChessStatus.Playing).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.Moves, moves)
            .SetProperty(g => g.Ply, ply + 1)
            .SetProperty(g => g.Status, status)
            .SetProperty(g => g.Result, result)
            .SetProperty(g => g.Reason, reason)
            .SetProperty(g => g.UpdatedAtUtc, now), ct);
        var updated = (await FindAsync(gameId, ct))!;
        if (saved == 0) return Rejected(ChessRoutes.OutOfSync, updated);
        return new ChessMoveResult(true, null, await PublishAsync(updated, ct));
    }

    public async Task<ChessMoveResult> ResignAsync(string userId, string gameId, CancellationToken ct)
    {
        var game = await FindAsync(gameId, ct);
        if (Check(game, userId) is { } error) return error;
        var result = game!.WhiteId == userId ? "0-1" : "1-0";
        var saved = await db.Games.Where(g => g.Id == gameId && g.Status == ChessStatus.Playing).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.Status, ChessStatus.Finished)
            .SetProperty(g => g.Result, result)
            .SetProperty(g => g.Reason, ChessEndReason.Resign)
            .SetProperty(g => g.UpdatedAtUtc, clock.GetUtcNow().UtcDateTime), ct);
        var updated = (await FindAsync(gameId, ct))!;
        if (saved == 0) return Rejected(ChessRoutes.GameOver, updated);
        return new ChessMoveResult(true, null, await PublishAsync(updated, ct));
    }

    public async Task<ChessGameDto> ToDtoAsync(ChessGameRecord game, CancellationToken ct)
    {
        var ids = new[] { game.WhiteId, game.BlackId }.OfType<string>().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName ?? u.Id, ct);
        var position = ChessGameReplay.Replay(game.MoveList) ?? ChessPosition.Start();
        return new ChessGameDto(game.Id, game.Code, game.WhiteId, Name(game.WhiteId), game.BlackId, Name(game.BlackId), game.Status, game.MoveList,
            position.ToFen(), position.WhiteToMove, position.InCheck, game.Result, game.Reason);

        string? Name(string? id) => id is null ? null : names.GetValueOrDefault(id) ?? id;
    }

    /// <summary>대국을 구독한 연결 모두에게 새 상태를 알린다.</summary>
    public async Task<ChessGameDto> PublishAsync(ChessGameRecord game, CancellationToken ct)
    {
        var dto = await ToDtoAsync(game, ct);
        await hub.Clients.Group(Group(game.Id)).SendAsync(ChessRoutes.GameUpdatedEvent, dto, ct);
        return dto;
    }

    private async Task<Result<ChessGameRecord>> TakeSeatAsync(string userId, ChessGameRecord game, CancellationToken ct)
    {
        if (game.WhiteId == userId) return Error.Conflict(ChessRoutes.OwnRoom, NeoText.Get("chess.own_room"));
        if (game.Status != ChessStatus.Waiting) return Error.Conflict(ChessRoutes.RoomFull, NeoText.Get("chess.already_started"));
        if (await CurrentAsync(userId, ct) is not null) return Error.Conflict(ChessRoutes.AlreadyPlaying, NeoText.Get("chess.already_playing"));

        var seated = await db.Games.Where(g => g.Id == game.Id && g.Status == ChessStatus.Waiting && g.BlackId == null).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.BlackId, userId)
            .SetProperty(g => g.Status, ChessStatus.Playing)
            .SetProperty(g => g.UpdatedAtUtc, clock.GetUtcNow().UtcDateTime), ct);
        if (seated == 0) return Error.Conflict(ChessRoutes.RoomFull, NeoText.Get("chess.taken"));
        var started = (await FindAsync(game.Id, ct))!;
        await PublishAsync(started, ct);   // 기다리던 사람에게: 대국 시작
        return Result.Success(started);
    }

    private ChessMoveResult? Check(ChessGameRecord? game, string userId)
    {
        if (game is null) return new ChessMoveResult(false, ChessRoutes.GameNotFound, null);
        if (!game.HasPlayer(userId)) return new ChessMoveResult(false, ChessRoutes.NotYourGame, null);
        if (game.Status == ChessStatus.Waiting) return Rejected(ChessRoutes.NotStarted, game);
        if (game.Status == ChessStatus.Finished) return Rejected(ChessRoutes.GameOver, game);
        return null;
    }

    /// <summary>거절 — 지금 대국 상태를 함께 돌려줘 클라이언트가 판을 맞춘다.</summary>
    private ChessMoveResult Rejected(string error, ChessGameRecord game) => new(false, error, ToDtoAsync(game, CancellationToken.None).GetAwaiter().GetResult());

    private static string NewCode() => string.Concat(Enumerable.Range(0, 6).Select(_ => CodeLetters[RandomNumberGenerator.GetInt32(CodeLetters.Length)]));
}

/// <summary>
/// 실시간 허브: 대국 구독 · 수 · 기권 · 접속자 목록. 접속 · 중복 접속 kick · 접속 / 퇴장 알림은 NeoHub 가 한다.
/// 재접속(SignalR 자동 재연결 · 앱 재시작)하면 연결 ID 가 바뀌어 그룹에서 빠지므로 클라이언트가 Watch 를 다시 부른다.
/// </summary>
public sealed class ChessHub(ChessService chess, ChessDbContext db) : NeoHub
{
    public async Task<ChessGameDto?> Watch(string gameId)
    {
        var game = await chess.FindAsync(gameId, Context.ConnectionAborted);
        if (game is null || UserId is not { } userId || !game.HasPlayer(userId)) return null;
        await Groups.AddToGroupAsync(Context.ConnectionId, ChessService.Group(gameId), Context.ConnectionAborted);
        return await chess.ToDtoAsync(game, Context.ConnectionAborted);
    }

    public Task<ChessMoveResult> Move(string gameId, string uci, int ply)
        => chess.MoveAsync(UserId!, gameId, uci, ply, Context.ConnectionAborted);

    public Task<ChessMoveResult> Resign(string gameId) => chess.ResignAsync(UserId!, gameId, Context.ConnectionAborted);

    public async Task<IReadOnlyList<ChessPlayerDto>> OnlinePlayers()
    {
        var page = await Presence.GetOnlineUsersAsync(take: ChessRoutes.MaxListedPlayers, cancellationToken: Context.ConnectionAborted);
        var names = await db.Users.Where(u => page.UserIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, Context.ConnectionAborted);
        return page.UserIds.Select(id => new ChessPlayerDto(id, names.GetValueOrDefault(id) ?? id)).ToList();
    }
}

public static class ChessApi
{
    public static IEndpointRouteBuilder MapChessApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Chess").RequireAuthorization();

        api.MapPost(ChessRoutes.Rooms, async (ClaimsPrincipal user, ChessService chess, HttpContext http, CancellationToken ct) =>
            await Reply(await chess.CreateRoomAsync(UserId(user), isPublic: false, ct), chess, http, ct))
            .RequireRateLimiting("chess-rooms").WithName("CreateRoom").Produces<ChessGameDto>().ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost("api/chess/rooms/{code}/join", async (string code, ClaimsPrincipal user, ChessService chess, HttpContext http, CancellationToken ct) =>
            await Reply(await chess.JoinAsync(UserId(user), code, ct), chess, http, ct))
            .RequireRateLimiting("chess-rooms").WithName("JoinRoom").Produces<ChessGameDto>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost(ChessRoutes.Match, async (ClaimsPrincipal user, ChessService chess, HttpContext http, CancellationToken ct) =>
            await Reply(await chess.MatchAsync(UserId(user), ct), chess, http, ct))
            .RequireRateLimiting("chess-rooms").WithName("QuickMatch").Produces<ChessGameDto>();

        api.MapGet(ChessRoutes.Current, async (ClaimsPrincipal user, ChessService chess, HttpContext http, CancellationToken ct) =>
            await chess.CurrentAsync(UserId(user), ct) is { } game
                ? Results.Ok(await chess.ToDtoAsync(game, ct))
                : NeoResults.Problem(Error.NotFound(ChessRoutes.GameNotFound, NeoText.Get("chess.no_current")), http))
            .WithName("CurrentGame").Produces<ChessGameDto>().ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("api/chess/games/{id}", async (string id, ClaimsPrincipal user, ChessService chess, HttpContext http, CancellationToken ct) =>
            await chess.FindAsync(id, ct) is { } game && game.HasPlayer(UserId(user))
                ? Results.Ok(await chess.ToDtoAsync(game, ct))
                : NeoResults.Problem(Error.NotFound(ChessRoutes.GameNotFound, NeoText.Get("chess.no_game")), http))
            .WithName("GetGame").Produces<ChessGameDto>().ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> Reply(Result<ChessGameRecord> result, ChessService chess, HttpContext http, CancellationToken ct)
        => result.IsSuccess ? Results.Ok(await chess.ToDtoAsync(result.Value, ct)) : NeoResults.Problem(result.Error, http);

    private static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub")!;
}
