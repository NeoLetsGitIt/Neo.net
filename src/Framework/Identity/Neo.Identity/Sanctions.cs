using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Neo.Core.Abstractions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;
using Neo.Infrastructure.Caching;
using Neo.Infrastructure.Realtime;
using Neo.Web.Security;

namespace Neo.Identity;

/// <summary>"Neo:Identity:Sanctions" — 회원 제재 (이용 정지 · 영구 정지). 기본 꺼짐.</summary>
public sealed class SanctionOptions
{
    /// <summary>켜면 로그인 · 토큰 갱신 · 모든 인증 요청 · 허브 연결에서 제재를 확인하고, 관리자 API(MapNeoSanctionEndpoints)를 쓸 수 있다.</summary>
    public bool Enabled { get; set; }

    /// <summary>관리자 API 에 필요한 역할 (기본 "Admin").</summary>
    public string AdminRole { get; set; } = "Admin";

    /// <summary>
    /// 사용자마다 "지금 제재 중인가" 를 캐시하는 시간 (초, 기본 30). 요청마다 확인하므로 DB 대신 캐시(ICacheService — Redis 면 서버 간 공유)를 본다.
    /// 적용 · 해제하면 그 서버의 캐시는 바로 지운다 (Redis 캐시면 모든 서버에 바로 반영).
    /// </summary>
    public int CacheSeconds { get; set; } = 30;
}

/// <summary>제재 기록 (테이블 NeoUserSanctions). 해제해도 지우지 않는다 — 이력.</summary>
public class NeoUserSanction
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>사유 (사용자에게 보인다).</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>운영자 메모.</summary>
    public string? Note { get; set; }

    public DateTime StartsAtUtc { get; set; }

    /// <summary>종료 시각. null 이면 영구.</summary>
    public DateTime? EndsAtUtc { get; set; }

    /// <summary>적용한 관리자 (회원 ID).</summary>
    public string? CreatedBy { get; set; }

    public DateTime? LiftedAtUtc { get; set; }

    public string? LiftedBy { get; set; }

    public string? LiftReason { get; set; }

    public bool IsActiveAt(DateTime nowUtc) => LiftedAtUtc is null && StartsAtUtc <= nowUtc && (EndsAtUtc is null || EndsAtUtc > nowUtc);

    public SanctionDto ToDto(DateTime nowUtc)
        => new(Id, UserId, Reason, Note, StartsAtUtc, EndsAtUtc, CreatedBy, LiftedAtUtc, LiftedBy, LiftReason, IsActiveAt(nowUtc));

    internal static void Configure<TUser>(ModelBuilder builder) where TUser : class
    {
        builder.Entity<NeoUserSanction>(e =>
        {
            e.ToTable("NeoUserSanctions");
            e.HasKey(s => s.Id);
            e.Property(s => s.UserId).IsRequired();
            e.Property(s => s.Reason).HasMaxLength(100).IsRequired();
            e.Property(s => s.Note).HasMaxLength(1000);
            e.Property(s => s.CreatedBy).HasMaxLength(450);
            e.Property(s => s.LiftedBy).HasMaxLength(450);
            e.Property(s => s.LiftReason).HasMaxLength(1000);
            e.HasIndex(s => s.UserId);
            // 회원을 지우면 제재 이력도 함께 지운다
            e.HasOne<TUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>제재 저장소. 기본 구현은 회원 DbContext(NeoIdentityDbContext) 의 NeoUserSanctions 테이블.</summary>
public interface ISanctionStore
{
    Task AddAsync(NeoUserSanction sanction, CancellationToken cancellationToken = default);

    Task<NeoUserSanction?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>회원의 제재 기록 (최근 것부터).</summary>
    Task<IReadOnlyList<NeoUserSanction>> ListAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>지금 유효한 제재 중 가장 늦게 끝나는 것 (영구가 있으면 영구). 없으면 null.</summary>
    Task<NeoUserSanction?> FindActiveAsync(string userId, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>아직 해제되지 않았으면 해제한다 (조건부 UPDATE). 해제했으면 true.</summary>
    Task<bool> TryLiftAsync(Guid id, DateTime nowUtc, string? liftedBy, string? reason, CancellationToken cancellationToken = default);
}

/// <summary>EF Core 저장소. TContext 모델에 <see cref="NeoUserSanction"/> 이 있어야 한다 (NeoIdentityDbContext 가 넣는다).</summary>
public sealed class EfSanctionStore<TContext> : ISanctionStore where TContext : DbContext
{
    private readonly TContext _db;

    public EfSanctionStore(TContext db) => _db = db;

    private DbSet<NeoUserSanction> Sanctions => _db.Set<NeoUserSanction>();

    public async Task AddAsync(NeoUserSanction sanction, CancellationToken cancellationToken = default)
    {
        Sanctions.Add(sanction);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _db.Entry(sanction).State = EntityState.Detached;
        }
    }

    public Task<NeoUserSanction?> FindAsync(Guid id, CancellationToken cancellationToken = default)
        => Sanctions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<IReadOnlyList<NeoUserSanction>> ListAsync(string userId, CancellationToken cancellationToken = default)
        => await Sanctions.AsNoTracking().Where(s => s.UserId == userId).OrderByDescending(s => s.StartsAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<NeoUserSanction?> FindActiveAsync(string userId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var active = await Sanctions.AsNoTracking()
            .Where(s => s.UserId == userId && s.LiftedAtUtc == null && s.StartsAtUtc <= nowUtc && (s.EndsAtUtc == null || s.EndsAtUtc > nowUtc))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return active.OrderBy(s => s.EndsAtUtc is null ? 0 : 1).ThenByDescending(s => s.EndsAtUtc).FirstOrDefault();
    }

    public async Task<bool> TryLiftAsync(Guid id, DateTime nowUtc, string? liftedBy, string? reason, CancellationToken cancellationToken = default)
        => await Sanctions.Where(s => s.Id == id && s.LiftedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.LiftedAtUtc, nowUtc)
                .SetProperty(s => s.LiftedBy, liftedBy)
                .SetProperty(s => s.LiftReason, reason), cancellationToken)
            .ConfigureAwait(false) == 1;
}

/// <summary>회원 제재: 적용 · 해제 · 조회, 그리고 지금 제재 중인지 (캐시).</summary>
public interface ISanctionService
{
    /// <summary>지금 유효한 제재 (캐시). 없으면 null.</summary>
    Task<SanctionDto?> GetActiveAsync(string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SanctionDto>> ListAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>제재를 적용하고 그 사용자의 실시간 연결을 끊는다 (neo.kicked "sanctioned").</summary>
    Task<Result<SanctionDto>> ApplyAsync(string userId, ApplySanctionRequest request, string? actorId, CancellationToken cancellationToken = default);

    Task<Result<SanctionDto>> LiftAsync(Guid sanctionId, LiftSanctionRequest request, string? actorId, CancellationToken cancellationToken = default);
}

/// <summary>제재 오류 (403 account.sanctioned + sanctionReason · sanctionEndsAtUtc).</summary>
public static class SanctionErrors
{
    public static Error Sanctioned(SanctionDto sanction) => new(
        SanctionProblemFields.Code,
        sanction.EndsAtUtc is { } ends ? NeoText.Get("account.sanctioned_until", sanction.Reason, ends) : NeoText.Get("account.sanctioned", sanction.Reason),
        ErrorType.Forbidden)
    {
        Extensions = new Dictionary<string, object?>
        {
            [SanctionProblemFields.Reason] = sanction.Reason,
            [SanctionProblemFields.EndsAtUtc] = sanction.EndsAtUtc,
        },
    };
}

public sealed class SanctionService<TUser> : ISanctionService where TUser : NeoUser
{
    private const int MaxReason = 100;
    private const int MaxNote = 1000;

    private readonly ISanctionStore _store;
    private readonly Microsoft.AspNetCore.Identity.UserManager<TUser> _users;
    private readonly ICacheService _cache;
    private readonly IRealtimeConnectionManager _connections;
    private readonly IEnumerable<IAdditionalConnectionManager> _additionalConnections;
    private readonly IClock _clock;
    private readonly SanctionOptions _options;
    private readonly ILogger<SanctionService<TUser>> _logger;

    public SanctionService(
        ISanctionStore store,
        Microsoft.AspNetCore.Identity.UserManager<TUser> users,
        ICacheService cache,
        IRealtimeConnectionManager connections,
        IClock clock,
        NeoIdentityOptions options,
        ILogger<SanctionService<TUser>> logger,
        IEnumerable<IAdditionalConnectionManager>? additionalConnections = null)
    {
        _store = store;
        _users = users;
        _cache = cache;
        _connections = connections;
        _additionalConnections = additionalConnections ?? [];
        _clock = clock;
        _options = options.Sanctions;
        _logger = logger;
    }

    internal static string CacheKey(string userId) => "neo:sanction:" + userId;

    public async Task<SanctionDto?> GetActiveAsync(string userId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var cached = await _cache.GetAsync<SanctionCacheEntry>(CacheKey(userId), cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            // 캐시한 제재가 그 사이 끝났으면 다시 본다
            if (cached.Active is null || cached.Active.EndsAtUtc is null || cached.Active.EndsAtUtc > now) return cached.Active;
        }

        var active = await _store.FindActiveAsync(userId, now, cancellationToken).ConfigureAwait(false);
        var dto = active?.ToDto(now);
        var ttl = TimeSpan.FromSeconds(Math.Max(1, _options.CacheSeconds));
        if (dto?.EndsAtUtc is { } ends && ends - now < ttl) ttl = ends - now;
        if (ttl > TimeSpan.Zero) await _cache.SetAsync(CacheKey(userId), new SanctionCacheEntry { Active = dto }, ttl, cancellationToken).ConfigureAwait(false);
        return dto;
    }

    public async Task<IReadOnlyList<SanctionDto>> ListAsync(string userId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        return (await _store.ListAsync(userId, cancellationToken).ConfigureAwait(false)).Select(s => s.ToDto(now)).ToList();
    }

    public async Task<Result<SanctionDto>> ApplyAsync(string userId, ApplySanctionRequest request, string? actorId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0 || reason.Length > MaxReason)
            return Result.Failure<SanctionDto>(Field(nameof(request.Reason), reason.Length == 0 ? NeoText.Get("account.sanction_reason_required") : NeoText.Get("neo.validation.value_max_length", MaxReason)));
        if (request.Note is { Length: > MaxNote })
            return Result.Failure<SanctionDto>(Field(nameof(request.Note), NeoText.Get("neo.validation.value_max_length", MaxNote)));

        DateTime? ends = request.EndsAtUtc is { } at
            ? DateTime.SpecifyKind(at, DateTimeKind.Utc)
            : request.DurationMinutes is { } minutes ? now.AddMinutes(minutes) : null;
        if (ends is not null && ends <= now)
            return Result.Failure<SanctionDto>(Field(request.EndsAtUtc is not null ? nameof(request.EndsAtUtc) : nameof(request.DurationMinutes), NeoText.Get("account.sanction_end_invalid")));

        if (await _users.FindByIdAsync(userId).ConfigureAwait(false) is null)
            return Result.Failure<SanctionDto>(Error.NotFound("account.user_not_found", NeoText.Get("account.user_not_found")));

        var sanction = new NeoUserSanction
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Reason = reason,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            StartsAtUtc = now,
            EndsAtUtc = ends,
            CreatedBy = actorId,
        };
        await _store.AddAsync(sanction, cancellationToken).ConfigureAwait(false);
        await _cache.RemoveAsync(CacheKey(userId), cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("회원 제재: {UserId} 사유 {Reason} 종료 {EndsAtUtc} (적용 {ActorId})", userId, reason, ends?.ToString("O") ?? "영구", actorId);

        // 실시간 연결 + 다른 연결(존 서버 월드 세션 등)
        foreach (var connections in _additionalConnections.Prepend(_connections))
        {
            try
            {
                await connections.DisconnectUserAsync(userId, "sanctioned", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 제재는 저장됐다 — 연결은 다음 요청 · 재접속 때 가드가 막는다
                _logger.LogError(ex, "제재한 회원의 연결을 끊지 못했다 ({Manager}): {UserId}", connections.GetType().Name, userId);
            }
        }

        return Result.Success(sanction.ToDto(now));
    }

    public async Task<Result<SanctionDto>> LiftAsync(Guid sanctionId, LiftSanctionRequest request, string? actorId, CancellationToken cancellationToken = default)
    {
        if (request.Reason is { Length: > MaxNote })
            return Result.Failure<SanctionDto>(Field(nameof(request.Reason), NeoText.Get("neo.validation.value_max_length", MaxNote)));

        var sanction = await _store.FindAsync(sanctionId, cancellationToken).ConfigureAwait(false);
        if (sanction is null) return Result.Failure<SanctionDto>(Error.NotFound("account.sanction_not_found", NeoText.Get("account.sanction_not_found")));

        var now = _clock.UtcNow;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (!await _store.TryLiftAsync(sanctionId, now, actorId, reason, cancellationToken).ConfigureAwait(false))
            return Result.Failure<SanctionDto>(Error.Conflict("account.sanction_already_lifted", NeoText.Get("account.sanction_already_lifted")));

        await _cache.RemoveAsync(CacheKey(sanction.UserId), cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("회원 제재 해제: {UserId} 제재 {SanctionId} (해제 {ActorId})", sanction.UserId, sanctionId, actorId);

        sanction.LiftedAtUtc = now;
        sanction.LiftedBy = actorId;
        sanction.LiftReason = reason;
        return Result.Success(sanction.ToDto(now));
    }

    private static Error Field(string name, string message)
        => Error.Validation(message, new Dictionary<string, string[]> { [name] = [message] });

    /// <summary>캐시 값 ("제재 없음" 도 캐시한다).</summary>
    public sealed class SanctionCacheEntry
    {
        public SanctionDto? Active { get; set; }
    }
}

/// <summary>모든 인증 요청에서 제재를 확인한다 (<see cref="IUserAccessGuard"/> — UseNeoWeb 이 인증 직후 부른다).</summary>
public sealed class SanctionAccessGuard : IUserAccessGuard
{
    private readonly ISanctionService _sanctions;

    public SanctionAccessGuard(ISanctionService sanctions) => _sanctions = sanctions;

    public async ValueTask<Error?> CheckAsync(string userId, CancellationToken cancellationToken = default)
        => await _sanctions.GetActiveAsync(userId, cancellationToken).ConfigureAwait(false) is { } active ? SanctionErrors.Sanctioned(active) : null;
}
