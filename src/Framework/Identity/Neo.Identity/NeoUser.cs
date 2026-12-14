using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Neo.Core.Localization;
using Neo.Data.EntityFramework;

namespace Neo.Identity;

/// <summary>회원. 서비스별 추가 정보가 필요하면 상속한다.</summary>
public class NeoUser : IdentityUser
{
    public string? DisplayName { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? LastLoginAtUtc { get; set; }
}

/// <summary>
/// 회원 테이블(AspNetUsers 등)과 서비스 엔터티를 한 DB/한 컨텍스트에 두는 기반 클래스.
/// NeoDbContext 와 같은 규칙(매핑 자동 적용, 소프트 삭제 필터)을 적용한다.
/// </summary>
public abstract class NeoIdentityDbContext<TUser> : IdentityDbContext<TUser>
    where TUser : NeoUser
{
    protected NeoIdentityDbContext(DbContextOptions options) : base(options)
    {
    }

    /// <summary>앱·게임 클라이언트의 리프레시 토큰 (해시만 저장, 회전).</summary>
    public DbSet<NeoRefreshToken> RefreshTokens => Set<NeoRefreshToken>();

    /// <summary>회원 제재 기록 (Neo:Identity:Sanctions).</summary>
    public DbSet<NeoUserSanction> UserSanctions => Set<NeoUserSanction>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<TUser>().Property(u => u.DisplayName).HasMaxLength(100);
        RefreshTokenValues.Configure<TUser>(builder);
        NeoUserSanction.Configure<TUser>(builder);
        NeoModelConventions.Apply(builder, GetType().Assembly, this);
    }
}

/// <summary>Identity 오류 메시지를 요청 언어(NeoText 카탈로그 "identity.error.*")로 돌려준다.</summary>
public sealed class LocalizedIdentityErrorDescriber : IdentityErrorDescriber
{
    public override IdentityError DefaultError() => E(nameof(DefaultError), "identity.error.default");
    public override IdentityError DuplicateEmail(string email) => E(nameof(DuplicateEmail), "identity.error.duplicate_email", email);
    public override IdentityError DuplicateUserName(string userName) => E(nameof(DuplicateUserName), "identity.error.duplicate_username", userName);
    public override IdentityError InvalidEmail(string? email) => E(nameof(InvalidEmail), "identity.error.invalid_email");
    public override IdentityError InvalidUserName(string? userName) => E(nameof(InvalidUserName), "identity.error.invalid_username");
    public override IdentityError PasswordMismatch() => E(nameof(PasswordMismatch), "identity.error.password_mismatch");
    public override IdentityError PasswordTooShort(int length) => E(nameof(PasswordTooShort), "identity.error.password_too_short", length);
    public override IdentityError PasswordRequiresDigit() => E(nameof(PasswordRequiresDigit), "identity.error.password_requires_digit");
    public override IdentityError PasswordRequiresLower() => E(nameof(PasswordRequiresLower), "identity.error.password_requires_lower");
    public override IdentityError PasswordRequiresUpper() => E(nameof(PasswordRequiresUpper), "identity.error.password_requires_upper");
    public override IdentityError PasswordRequiresNonAlphanumeric() => E(nameof(PasswordRequiresNonAlphanumeric), "identity.error.password_requires_non_alphanumeric");
    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => E(nameof(PasswordRequiresUniqueChars), "identity.error.password_requires_unique_chars", uniqueChars);
    public override IdentityError UserLockoutNotEnabled() => E(nameof(UserLockoutNotEnabled), "identity.error.lockout_not_enabled");
    public override IdentityError InvalidToken() => E(nameof(InvalidToken), "identity.error.invalid_token");

    private static IdentityError E(string code, string key, params object?[] args) => new() { Code = code, Description = NeoText.Get(key, args) };
}
