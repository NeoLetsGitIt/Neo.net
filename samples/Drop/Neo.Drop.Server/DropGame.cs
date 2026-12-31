using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Identity;
using Neo.Infrastructure.Realtime;
using Neo.Realtime;
using Neo.Web;
using Neo.Web.Errors;
using Neo.Web.Idempotency;

namespace Neo.Drop.Server;

/// <summary>한 판. 시작할 때 시드를 정하고, 제출하면 서버가 다시 둔 점수를 남긴다 (한 번만).</summary>
public sealed class DropGameRecord
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public long Seed { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public long Score { get; set; }
    public int Lines { get; set; }
    public int Pieces { get; set; }
}

/// <summary>회원 · 원장 · 판 테이블.</summary>
public sealed class DropDbContext(DbContextOptions<DropDbContext> options) : NeoIdentityDbContext<NeoUser>(options)
{
    public DbSet<DropGameRecord> Games => Set<DropGameRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddNeoEconomy();
        builder.Entity<DropGameRecord>(game =>
        {
            game.ToTable("DropGames");
            game.Property(g => g.Id).HasMaxLength(32);
            game.Property(g => g.UserId).HasMaxLength(64);
            game.HasIndex(g => new { g.UserId, g.SubmittedAtUtc });
            game.HasIndex(g => new { g.SubmittedAtUtc, g.Score });
        });
    }
}

/// <summary>실시간 허브 — 접속 · 퇴장 알림(neo.presence) · 중복 접속 kick 은 NeoHub 가, 순위 변경 알림은 API 가 보낸다.</summary>
public sealed class DropHub : NeoHub;

public static class DropApi
{
    public static IEndpointRouteBuilder MapDropApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Drop").RequireAuthorization();

        // 새 판 — 시드를 서버가 정한다 (클라이언트가 좋은 조각 순서를 고를 수 없게)
        api.MapPost(DropRoutes.Games, async (ClaimsPrincipal user, DropDbContext db, TimeProvider clock, DropGameRules rules, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            var game = new DropGameRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                UserId = userId,
                Seed = RandomNumberGenerator.GetInt32(1, int.MaxValue),
                StartedAtUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.Games.Add(game);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new DropGameDto(game.Id, (uint)game.Seed, DropEngine.Width, DropEngine.Height, DropEngine.RulesVersion, rules.Points, rules.Fall));
        }).RequireRateLimiting("drop-games").WithName("StartGame").Produces<DropGameDto>();

        // 결과 제출 — 입력 기록을 다시 두어 점수를 계산하고, 보상을 원장에 (판 ID 가 참조 ID 라 한 판에 한 번만).
        // Idempotency-Key 필수: 응답을 못 받아 다시 보내도 같은 응답 (보상 두 번 없음).
        api.MapPost(DropRoutes.Result, async (string gameId, DropResultRequest request, ClaimsPrincipal user, DropDbContext db, ILedgerService ledger,
            IRealtimeNotifier realtime, TimeProvider clock, NeoRulesFile<DropGameRules> file, HttpContext http, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            var game = await db.Games.FirstOrDefaultAsync(g => g.Id == gameId && g.UserId == userId, ct);
            if (game is null) return NeoResults.Problem(Error.NotFound(DropRoutes.GameNotFound, NeoText.Get("drop.no_game")), http);
            if (game.SubmittedAtUtc is not null) return NeoResults.Problem(Error.Conflict(DropRoutes.AlreadySubmitted, NeoText.Get("drop.already_submitted")), http);

            var rules = file.At(game.StartedAtUtc);   // 그사이 값을 바꿨어도 이 판은 시작할 때의 값으로 센다
            var actions = request.Actions ?? "";
            if (actions.Length is 0 or > DropRoutes.MaxActions)
                return NeoResults.Problem(Error.Failure(DropRoutes.InvalidActions, NeoText.Get("drop.actions_length", DropRoutes.MaxActions)), http);

            var replay = DropEngine.Replay((uint)game.Seed, actions, rules.Points);
            if (replay.InvalidAt is { } at)
                return NeoResults.Problem(Error.Failure(DropRoutes.InvalidActions, NeoText.Get("drop.bad_action", at)) with
                {
                    Extensions = new Dictionary<string, object?> { ["at"] = at },
                }, http);
            if (replay.Score != request.Score || replay.Lines != request.Lines)
                return NeoResults.Problem(Error.Failure(DropRoutes.ScoreMismatch, NeoText.Get("drop.score_mismatch")) with
                {
                    Extensions = new Dictionary<string, object?> { ["score"] = replay.Score, ["lines"] = replay.Lines },
                }, http);

            var now = clock.GetUtcNow().UtcDateTime;
            if ((now - game.StartedAtUtc).TotalMilliseconds < (double)replay.Pieces * rules.Check.MinMillisecondsPerPiece)
                return NeoResults.Problem(Error.Failure(DropRoutes.TooFast, NeoText.Get("drop.too_fast")), http);

            // 먼저 차지한 요청만 기록한다 (다른 키로 동시에 보내도 한 번)
            var claimed = await db.Games.Where(g => g.Id == game.Id && g.SubmittedAtUtc == null).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.SubmittedAtUtc, now)
                .SetProperty(g => g.Score, replay.Score)
                .SetProperty(g => g.Lines, replay.Lines)
                .SetProperty(g => g.Pieces, replay.Pieces), ct);
            if (claimed == 0) return NeoResults.Problem(Error.Conflict(DropRoutes.AlreadySubmitted, NeoText.Get("drop.already_submitted")), http);

            var reward = rules.RewardFor(replay.Score, replay.Lines);
            long coins;
            if (reward > 0)
            {
                var receipt = await ledger.ApplyAsync(new LedgerOperation(userId, "drop.reward", game.Id, [AssetChange.Currency(DropRoutes.Coin, reward)]), ct);
                if (receipt.IsFailure) return NeoResults.Problem(receipt.Error, http);
                coins = receipt.Value.Entries.Single().BalanceAfter;
            }
            else
            {
                coins = await ledger.GetBalanceAsync(userId, AssetKinds.Currency, DropRoutes.Coin, ct);
            }

            var finished = db.Games.Where(g => g.SubmittedAtUtc != null);
            var best = await finished.Where(g => g.UserId == userId).MaxAsync(g => g.Score, ct);
            var previousBest = await finished.Where(g => g.UserId == userId && g.Id != game.Id).Select(g => (long?)g.Score).MaxAsync(ct);
            var rank = await RankAsync(finished, best, ct);
            var (from, to) = Today(now);
            var dailyBest = await finished.Where(g => g.UserId == userId && g.SubmittedAtUtc >= from && g.SubmittedAtUtc < to).MaxAsync(g => g.Score, ct);
            var dailyRank = await RankAsync(finished.Where(g => g.SubmittedAtUtc >= from && g.SubmittedAtUtc < to), dailyBest, ct);

            if (replay.Score == best && rank <= 10 && replay.Score > (previousBest ?? -1))
                await realtime.BroadcastAsync(DropRoutes.LeaderboardChangedEvent, new LeaderboardChangedDto(userId, NameOf(user, userId), replay.Score), ct);

            return Results.Ok(new DropResultDto(game.Id, replay.Score, replay.Lines, replay.Pieces, reward, coins, best,
                replay.Score > (previousBest ?? -1), rank, dailyRank));
        }).RequireIdempotency(required: true).RequireRateLimiting("drop-results").WithName("SubmitResult")
            .Produces<DropResultDto>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);

        // 순위표: 사용자마다 최고 점수 (전체 또는 오늘 — UTC). 같은 점수는 같은 순위.
        api.MapGet(DropRoutes.Leaderboard, async (string? period, int? take, ClaimsPrincipal user, DropDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            period = string.IsNullOrEmpty(period) ? "all" : period.ToLowerInvariant();
            if (period is not ("all" or "daily")) return NeoResults.Problem(Error.Validation(NeoText.Get("drop.bad_period")), http);
            var count = Math.Clamp(take ?? 10, 1, DropRoutes.MaxLeaderboardTake);

            var finished = db.Games.Where(g => g.SubmittedAtUtc != null);
            if (period == "daily")
            {
                var (from, to) = Today(clock.GetUtcNow().UtcDateTime);
                finished = finished.Where(g => g.SubmittedAtUtc >= from && g.SubmittedAtUtc < to);
            }

            var top = await finished.GroupBy(g => g.UserId).Select(g => new { UserId = g.Key, Best = g.Max(x => x.Score) })
                .OrderByDescending(x => x.Best).ThenBy(x => x.UserId).Take(count).ToListAsync(ct);
            var mine = await finished.Where(g => g.UserId == userId).Select(g => (long?)g.Score).MaxAsync(ct);

            var ids = top.Select(t => t.UserId).Append(userId).ToList();
            var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName ?? u.Id, ct);
            var entries = top.Select(t => new LeaderboardEntryDto(top.Count(o => o.Best > t.Best) + 1, t.UserId, names.GetValueOrDefault(t.UserId) ?? t.UserId, t.Best)).ToList();
            var me = mine is { } score ? new LeaderboardEntryDto(await RankAsync(finished, score, ct), userId, names.GetValueOrDefault(userId) ?? userId, score) : null;
            return Results.Ok(new LeaderboardDto(period, entries, me));
        }).WithName("GetLeaderboard").Produces<LeaderboardDto>();

        return endpoints;
    }

    /// <summary>순위 = 이 점수보다 최고 점수가 높은 사용자 수 + 1.</summary>
    private static async Task<int> RankAsync(IQueryable<DropGameRecord> games, long score, CancellationToken ct)
        => await games.GroupBy(g => g.UserId).Where(g => g.Max(x => x.Score) > score).CountAsync(ct) + 1;

    private static (DateTime From, DateTime To) Today(DateTime nowUtc) => (nowUtc.Date, nowUtc.Date.AddDays(1));

    private static string NameOf(ClaimsPrincipal user, string userId) => user.Identity?.Name ?? userId;

    private static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
}
