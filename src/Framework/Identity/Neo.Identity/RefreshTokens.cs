using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Neo.Identity;

/// <summary>
/// 由ы봽?덉떆 ?좏겙 (?뚯씠釉?NeoRefreshTokens). ?좏겙 ?먮Ц? ??ν븯吏 ?딄퀬 SHA-256 ?댁떆留??붾떎 ??DB 媛 ?덈룄 ?좏겙?쇰줈 ?????녿떎.
/// ??濡쒓렇?몄뿉???뚯쟾?쇰줈 ?댁뼱吏???좏겙?ㅼ? 媛숈? <see cref="FamilyId"/> 瑜?媛吏꾨떎. ?대? ?뚯쟾???좏겙???ㅼ떆 ?ㅻ㈃(?덉랬 ?섏떖) 洹?媛議깆쓣 紐⑤몢 ?먭린?쒕떎.
/// </summary>
public class NeoRefreshToken
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>?좏겙 ?먮Ц??SHA-256 (?뚮Ц??16吏꾩닔 64??.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>??踰덉쓽 濡쒓렇?몄뿉???쒖옉???뚯쟾 ?ъ뒳.</summary>
    public Guid FamilyId { get; set; }

    /// <summary>諛쒓툒 ?쒖젏???ъ슜??蹂댁븞 ?ㅽ꺃?? 鍮꾨?踰덊샇 蹂寃??깆쑝濡??ㅽ꺃?꾧? 諛붾뚮㈃ 媛깆떊??嫄곕??쒕떎.</summary>
    public string? SecurityStamp { get; set; }

    /// <summary>湲곌린 ?대쫫 (?좏깮 ??濡쒓렇???붿껌??DeviceName).</summary>
    public string? DeviceName { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? RevokedAtUtc { get; set; }

    /// <summary>?먭린 ?댁쑀: rotated(?뚯쟾) 쨌 logout 쨌 reuse(?ъ궗??媛먯?) 쨌 stamp(蹂댁븞 ?ㅽ꺃??蹂寃? 쨌 user(?ъ슜???놁쓬/?좉툑).</summary>
    public string? RevokedReason { get; set; }

    /// <summary>?뚯쟾?쇰줈 ???좏겙???泥댄븳 ?좏겙. 媛믪씠 ?덈뒗?????좏겙???ㅼ떆 ?ㅻ㈃ ?ъ궗?⑹씠??</summary>
    public Guid? ReplacedByTokenId { get; set; }
}

/// <summary>由ы봽?덉떆 ?좏겙 ??μ냼. 湲곕낯 援ы쁽? ?뚯썝 DbContext(NeoIdentityDbContext) ??NeoRefreshTokens ?뚯씠釉?</summary>
public interface IRefreshTokenStore
{
    Task AddAsync(NeoRefreshToken token, CancellationToken cancellationToken = default);

    Task<NeoRefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// ?꾩쭅 ?먭린?섏? ?딆? ?좏겙留??먭린?쒕떎 (議곌굔遺 UPDATE ???숈떆??媛숈? ?좏겙?쇰줈 媛깆떊?대룄 ?쒖そ留??닿릿??.
    /// ?먭린?덉쑝硫?true, ?대? ?먭린???덉뿀?쇰㈃ false.
    /// </summary>
    Task<bool> TryRevokeAsync(Guid id, DateTime nowUtc, string reason, Guid? replacedBy = null, CancellationToken cancellationToken = default);

    /// <summary>媛숈? 媛議깆쓽 ?댁븘 ?덈뒗 ?좏겙??紐⑤몢 ?먭린?섍퀬 媛쒖닔瑜??뚮젮以??</summary>
    Task<int> RevokeFamilyAsync(Guid familyId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default);

    /// <summary>?ъ슜?먯쓽 ?댁븘 ?덈뒗 ?좏겙??紐⑤몢 ?먭린?쒕떎 (紐⑤뱺 湲곌린 濡쒓렇?꾩썐).</summary>
    Task<int> RevokeAllForUserAsync(string userId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default);
}

/// <summary>EF Core ??μ냼. TContext 紐⑤뜽??<see cref="NeoRefreshToken"/> ???덉뼱???쒕떎 (NeoIdentityDbContext 媛 ?ｋ뒗??.</summary>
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
            // 媛숈? ?ㅼ퐫?꾩쓽 ?ㅻⅨ ?묒뾽(?뚯썝 ????????욎씠吏 ?딄쾶 異붿쟻???딅뒗??
            _db.Entry(token).State = EntityState.Detached;
        }
    }

    public Task<NeoRefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        => Tokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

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

/// <summary>由ы봽?덉떆 ?좏겙 ?먮Ц ?앹꽦怨??댁떆.</summary>
public static class RefreshTokenValues
{
    /// <summary>?먭린 ?댁쑀 媛?</summary>
    public const string Rotated = "rotated";
    public const string Logout = "logout";
    public const string Reuse = "reuse";
    public const string StampChanged = "stamp";
    public const string UserRejected = "user";

    /// <summary>32諛붿씠???쒖닔 ??Base64Url (43??.</summary>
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
            // ?뚯썝??吏?곕㈃ ?좏겙???④퍡 吏?대떎
            e.HasOne<TUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
