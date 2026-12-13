using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Neo.Identity;

/// <summary>
/// 리프레시 토큰 (테이블 NeoRefreshTokens). 토큰 원문은 저장하지 않고 SHA-256 해시만 둔다 — DB 가 새어도 토큰으로 쓸 수 없다.
/// 한 로그인에서 회전으로 이어진 토큰들은 같은 <see cref="FamilyId"/> 를 가진다. 이미 회전된 토큰이 다시 오면(탈취 의심) 그 family 를 모두 폐기한다
/// (단, 유예 시간 안의 재요청은 예외 — JwtOptions.RefreshReuseGraceSeconds).
/// </summary>
public class NeoRefreshToken
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>토큰 원문의 SHA-256 (소문자 16진수 64자).</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>한 번의 로그인에서 시작된 회전 사슬.</summary>
    public Guid FamilyId { get; set; }

    /// <summary>발급 시점의 사용자 보안 스탬프. 비밀번호 변경 등으로 스탬프가 바뀌면 갱신을 거부한다.</summary>
    public string? SecurityStamp { get; set; }

    /// <summary>기기 이름 (선택 — 로그인 요청의 DeviceName).</summary>
    public string? DeviceName { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    /// <summary>폐기 이유: rotated(회전) · retried(유예 재요청이 대신 회전) · logout · reuse(재사용 감지) · stamp(보안 스탬프 변경) · user(사용자 없음/잠금).</summary>
    public string? RevokedReason { get; set; }

    /// <summary>회전으로 이 토큰을 대체한 토큰. 값이 있는데 이 토큰이 다시 오면 재사용이다.</summary>
    public Guid? ReplacedByTokenId { get; set; }
}

/// <summary>리프레시 토큰 저장소. 기본 구현은 회원 DbContext(NeoIdentityDbContext) 의 NeoRefreshTokens 테이블.</summary>
public interface IRefreshTokenStore
{
    Task AddAsync(NeoRefreshToken token, CancellationToken cancellationToken = default);

    Task<NeoRefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    Task<NeoRefreshToken?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 아직 폐기되지 않은 토큰만 폐기한다 (조건부 UPDATE — 동시에 같은 토큰으로 갱신해도 한쪽만 이긴다).
    /// 폐기했으면 true, 이미 폐기돼 있었으면 false.
    /// </summary>
    Task<bool> TryRevokeAsync(Guid id, DateTime nowUtc, string reason, Guid? replacedBy = null, CancellationToken cancellationToken = default);

    /// <summary>같은 family 의 살아 있는 토큰을 모두 폐기하고 개수를 알려 준다.</summary>
    Task<int> RevokeFamilyAsync(Guid familyId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default);

    /// <summary>사용자의 살아 있는 토큰을 모두 폐기한다 (모든 기기 로그아웃).</summary>
    Task<int> RevokeAllForUserAsync(string userId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default);
}

/// <summary>EF Core 저장소. TContext 모델에 <see cref="NeoRefreshToken"/> 이 있어야 한다 (NeoIdentityDbContext 가 넣는다).</summary>
public sealed class EfRefreshTokenStore<TContext> : IRefreshTokenStore where TContext : DbContext
{
    private readonly TContext _db;

    public EfRefreshTokenStore(TContext db) => _db = db;

    private DbSet<NeoRefreshToken> Tokens => _db.Set<NeoRefreshToken>();

    public async Task AddAsync(NeoRefreshToken token, CancellationToken cancellationToken = default)
    {
        Tokens.Add(token);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // 같은 스코프의 다른 작업(회원 저장 등)과 엉키지 않게 추적을 끊는다
            _db.Entry(token).State = EntityState.Detached;
        }
    }

    public Task<NeoRefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Tokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    public Task<NeoRefreshToken?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => Tokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<bool> TryRevokeAsync(Guid id, DateTime nowUtc, string reason, Guid? replacedBy = null, CancellationToken cancellationToken = default)
        => await Tokens.Where(t => t.Id == id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedAtUtc, nowUtc)
                .SetProperty(t => t.RevokedReason, reason)
                .SetProperty(t => t.ReplacedByTokenId, replacedBy), cancellationToken)
            .ConfigureAwait(false) == 1;

    public Task<int> RevokeFamilyAsync(Guid familyId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default)
        => Tokens.Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, nowUtc).SetProperty(t => t.RevokedReason, reason), cancellationToken);

    public Task<int> RevokeAllForUserAsync(string userId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default)
        => Tokens.Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAtUtc, nowUtc).SetProperty(t => t.RevokedReason, reason), cancellationToken);
}

/// <summary>리프레시 토큰 원문 생성과 해시.</summary>
public static class RefreshTokenValues
{
    /// <summary>폐기 이유 값.</summary>
    public const string Rotated = "rotated";
    /// <summary>유예 시간 안의 재요청이 후속 토큰을 대신 회전했다 (토큰 주인이 쓴 것이 아니다 — 재사용 판단에서 rotated 와 구분).</summary>
    public const string Retried = "retried";
    public const string Logout = "logout";
    public const string Reuse = "reuse";
    public const string StampChanged = "stamp";
    public const string UserRejected = "user";

    /// <summary>32바이트 난수 → Base64Url (43자).</summary>
    public static string Create() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static void Configure<TUser>(ModelBuilder builder) where TUser : class
    {
        builder.Entity<NeoRefreshToken>(e =>
        {
            e.ToTable("NeoRefreshTokens");
            e.HasKey(t => t.Id);
            e.Property(t => t.UserId).IsRequired(); // 길이는 회원 키(AspNetUsers.Id)와 같게 공급자가 정한다
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(t => t.SecurityStamp).HasMaxLength(256);
            e.Property(t => t.DeviceName).HasMaxLength(100);
            e.Property(t => t.RevokedReason).HasMaxLength(20);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasIndex(t => t.UserId);
            // 회원을 지우면 토큰도 함께 지운다
            e.HasOne<TUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
