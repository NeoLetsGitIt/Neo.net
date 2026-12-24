using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Neo.Core.Abstractions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;
using Neo.Web.Security;

namespace Neo.Identity;

/// <summary>
/// 앱·게임 클라이언트의 리프레시 토큰 (api/account/token/refresh · revoke).
/// 기본 구현은 <see cref="AccountTokenService{TUser}"/>.
/// </summary>
public interface IAccountTokenService
{
    /// <summary>리프레시 토큰 → 새 액세스 토큰 + 새 리프레시 토큰 (회전). 회전된 토큰을 다시 쓰면 같은 로그인의 토큰을 모두 폐기한다.</summary>
    Task<Result<TokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>이 기기 로그아웃 — 토큰이 속한 로그인 사슬을 폐기한다. 토큰이 없어도 성공.</summary>
    Task<Result> RevokeTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>모든 기기 로그아웃 — 사용자의 리프레시 토큰을 모두 폐기하고 개수를 돌려준다 (이미 발급된 액세스 토큰은 만료까지 유효).</summary>
    Task<int> RevokeAllTokensAsync(string userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// 토큰의 발급 · 회전 · 폐기. 누구에게 줄지(비밀번호 · 게스트 · 외부 로그인 확인)는 <see cref="AccountService{TUser}"/> 가 정하고, 여기서는 제재만 다시 본다.
/// JWT(Neo:Jwt) 나 리프레시 토큰 저장소를 등록하지 않은 서비스에서는 그 부분이 null 이다.
/// </summary>
public sealed class AccountTokenService<TUser> : IAccountTokenService where TUser : NeoUser
{
    private readonly UserManager<TUser> _users;
    private readonly AccountMembers<TUser> _members;
    private readonly IClock _clock;
    private readonly ILogger<AccountTokenService<TUser>> _logger;
    private readonly IJwtTokenService? _jwt;
    private readonly JwtOptions? _options;
    private readonly IRefreshTokenStore? _store;

    public AccountTokenService(
        UserManager<TUser> users,
        AccountMembers<TUser> members,
        IClock clock,
        ILogger<AccountTokenService<TUser>> logger,
        IJwtTokenService? jwt = null,
        JwtOptions? options = null,
        IRefreshTokenStore? store = null)
    {
        _users = users;
        _members = members;
        _clock = clock;
        _logger = logger;
        _jwt = jwt;
        _options = options;
        _store = store;
    }

    /// <summary>
    /// 액세스 토큰(JWT) + 리프레시 토큰을 발급한다.
    /// familyId · refreshTokenId 는 회전(token/refresh)에서만 준다 — 같은 로그인 사슬을 잇고, 이전 토큰이 가리킬 새 토큰 ID 를 맞춘다.
    /// </summary>
    public async Task<Result<TokenResponse>> IssueAsync(
        TUser user, string? deviceName, Guid? familyId = null, Guid? refreshTokenId = null, bool touchLastLogin = true, CancellationToken cancellationToken = default)
    {
        if (_jwt is null)
            return Result.Failure<TokenResponse>(Error.Failure("account.jwt_disabled", NeoText.Get("account.jwt_disabled")));

        // 제재 중이면 어떤 로그인(비밀번호 · 게스트 · 외부 토큰 · 갱신)으로도 토큰을 주지 않는다
        if (await _members.SanctionedAsync(user, cancellationToken).ConfigureAwait(false) is { } sanctioned) return Result.Failure<TokenResponse>(sanctioned);

        if (touchLastLogin) await _members.TouchLastLoginAsync(user).ConfigureAwait(false);
        var dto = await _members.ToDtoAsync(user).ConfigureAwait(false);
        var claims = dto.DisplayName is null ? null : new[] { new Claim("display_name", dto.DisplayName) };
        var token = _jwt.CreateToken(user.Id, user.Email, dto.Roles, claims);
        var response = new TokenResponse(token.Token, token.ExpiresAtUtc, dto);

        // 리프레시 토큰: 저장소가 있고 Neo:Jwt:RefreshTokenDays > 0 일 때만
        var days = _options?.RefreshTokenDays ?? 0;
        if (_store is null || days <= 0) return Result.Success(response);

        var raw = RefreshTokenValues.Create();
        var now = _clock.UtcNow;
        var refresh = new NeoRefreshToken
        {
            Id = refreshTokenId ?? Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = RefreshTokenValues.Hash(raw),
            FamilyId = familyId ?? Guid.NewGuid(),
            SecurityStamp = await _users.GetSecurityStampAsync(user).ConfigureAwait(false),
            DeviceName = DeviceNameOf(deviceName),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(days),
        };
        await _store.AddAsync(refresh, cancellationToken).ConfigureAwait(false);
        return Result.Success(response with { RefreshToken = raw, RefreshExpiresAtUtc = refresh.ExpiresAtUtc });
    }

    // ─────────────────────────────────────────────── 리프레시 토큰

    public async Task<Result<TokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        if (_store is null || string.IsNullOrWhiteSpace(request.RefreshToken))
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var now = _clock.UtcNow;
        var current = await _store.FindByHashAsync(RefreshTokenValues.Hash(request.RefreshToken.Trim()), cancellationToken).ConfigureAwait(false);
        if (current is null) return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var viaGrace = false;
        if (current.RevokedAtUtc is not null)
        {
            // 회전된 토큰이 짧은 유예 시간 안에 다시 왔고 후속 토큰이 아직 쓰이지 않았다 = 응답을 못 받은 클라이언트의 재시도.
            // 후속 토큰을 대신 회전한다 (후속 토큰 원문은 저장하지 않으므로 돌려줄 수 없다 — 새 쌍을 발급하고 후속 토큰은 폐기).
            var (successor, inFlight) = await GraceSuccessorAsync(current, now, cancellationToken).ConfigureAwait(false);
            if (successor is null)
            {
                // 이미 회전된 토큰이 다시 왔다 = 누군가 옛 토큰을 갖고 있다 (탈취 의심). 정상 사용자도 다시 로그인해야 하지만 공격자를 끊는다.
                // 단, 회전이 아직 끝나지 않았으면(후속 토큰이 저장되기 전) 재사용이 아니라 동시 요청이다 — 폐기하면 곧 저장될 후속 토큰까지 지운다.
                if (!inFlight && current.ReplacedByTokenId is not null && current.RevokedReason is (RefreshTokenValues.Rotated or RefreshTokenValues.Retried))
                {
                    var revoked = await _store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.Reuse, cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning("리프레시 토큰 재사용 감지 — 같은 로그인의 토큰 {Count}개 폐기: {UserId} (family {FamilyId})", revoked, current.UserId, current.FamilyId);
                }

                return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
            }

            _logger.LogInformation("리프레시 토큰 유예 시간 안의 재요청 — 후속 토큰을 회전: {UserId} (family {FamilyId})", current.UserId, current.FamilyId);
            current = successor;
            viaGrace = true;
        }

        if (current.ExpiresAtUtc <= now) return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var user = await _users.FindByIdAsync(current.UserId).ConfigureAwait(false);
        if (user is null)
        {
            await _store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.UserRejected, cancellationToken).ConfigureAwait(false);
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
        }

        if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
        if (_members.MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());

        // 제재 중: 회전하지 않고 거절한다 — 리프레시 토큰은 그대로 두어 기간이 끝나면 다시 쓸 수 있다
        if (await _members.SanctionedAsync(user, cancellationToken).ConfigureAwait(false) is { } sanctioned) return Result.Failure<TokenResponse>(sanctioned);

        // 비밀번호 변경·재설정, 2단계 인증 변경, 소셜 연결 해제 등으로 보안 스탬프가 바뀌면 그 전에 받은 리프레시 토큰은 모두 무효
        if (!string.Equals(current.SecurityStamp, await _users.GetSecurityStampAsync(user).ConfigureAwait(false), StringComparison.Ordinal))
        {
            await _store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.StampChanged, cancellationToken).ConfigureAwait(false);
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
        }

        // 회전: 이전 토큰을 먼저 폐기(조건부) — 같은 토큰으로 동시에 갱신하면 한쪽만 성공한다.
        // 유예 재요청이 후속 토큰을 대신 회전했으면 retried 로 적는다 — 후속 토큰의 주인이 쓴 것(rotated, 재사용 판단 근거)과 구분한다.
        var nextId = Guid.NewGuid();
        var reason = viaGrace ? RefreshTokenValues.Retried : RefreshTokenValues.Rotated;
        if (!await _store.TryRevokeAsync(current.Id, now, reason, nextId, cancellationToken).ConfigureAwait(false))
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        return await IssueAsync(user, current.DeviceName, current.FamilyId, nextId, touchLastLogin: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 유예 시간 안에 다시 온 회전된 토큰이면 지금 살아 있는 후속 토큰을, 아니면 null.
    /// <para>
    /// 왜 후속 토큰을 회전하나: 서버는 토큰 원문을 저장하지 않아 잃어버린 응답(후속 토큰)을 다시 줄 수 없다. 대신 후속 토큰을 조건부로 폐기하고
    /// 새 쌍을 발급한다 — family 안에 살아 있는 토큰은 언제나 하나뿐이고, 동시에 두 요청이 와도 조건부 UPDATE 로 한쪽만 성공한다.
    /// 후속 토큰을 그 주인이 썼다면(rotated) 정상 클라이언트가 응답을 받았다는 뜻이므로 옛 토큰은 재사용으로 본다.
    /// 같은 옛 토큰의 다른 유예 재요청이 후속 토큰을 대신 회전했다면(retried) 그 다음 후속 토큰으로 따라간다 — 같은 토큰으로 여러 요청이
    /// 동시에 오는 경우(앱이 여러 곳에서 동시에 갱신)다.
    /// 유예 시간 안에 옛 토큰을 훔친 공격자도 이 길로 새 쌍을 받을 수 있지만, 그러면 정상 클라이언트의 후속 토큰이 폐기되어
    /// 다음 갱신이 재사용으로 감지되고(유예 밖) family 가 통째로 폐기된다 — 창은 RefreshReuseGraceSeconds 로 좁게 둔다.
    /// </para>
    /// <para>
    /// InFlight: 따라간 후속 토큰이 아직 저장되지 않았다. 회전은 옛 토큰 폐기(후속 Id 기록) 뒤에 후속 토큰을 저장하므로
    /// 그 사이에 온 동시 요청이다 — 재사용으로 보면 곧 저장될 후속 토큰까지 폐기되어 살아 있는 토큰이 하나도 남지 않는다.
    /// </para>
    /// </summary>
    private async Task<(NeoRefreshToken? Successor, bool InFlight)> GraceSuccessorAsync(NeoRefreshToken rotated, DateTime now, CancellationToken cancellationToken)
    {
        var grace = _options?.RefreshReuseGraceSeconds ?? 0;
        if (grace <= 0) return (null, false);

        var node = rotated;
        for (var hop = 0; hop < MaxGraceHops; hop++)
        {
            if (node.RevokedReason is not (RefreshTokenValues.Rotated or RefreshTokenValues.Retried)
                || node.ReplacedByTokenId is not { } successorId
                || node.RevokedAtUtc is not { } rotatedAt
                || now - rotatedAt > TimeSpan.FromSeconds(grace))
                return (null, false);

            var successor = await _store!.FindByIdAsync(successorId, cancellationToken).ConfigureAwait(false);
            if (successor is null) return (null, true);
            if (successor.RevokedAtUtc is null) return (successor, false);
            if (successor.RevokedReason != RefreshTokenValues.Retried) return (null, false); // 주인이 썼다 → 재사용
            node = successor;
        }

        return (null, false);
    }

    /// <summary>유예 재요청이 따라갈 회전 사슬의 최대 길이 (유예 시간 안에 같은 토큰으로 이만큼 넘게 재요청하면 재사용으로 본다).</summary>
    private const int MaxGraceHops = 8;

    public async Task<Result> RevokeTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        if (_store is null || string.IsNullOrWhiteSpace(request.RefreshToken)) return Result.Success();

        // 이 기기의 로그인 사슬 전체를 끊는다. 토큰이 없거나 이미 폐기됐어도 성공 (토큰 존재 여부를 알리지 않는다)
        var current = await _store.FindByHashAsync(RefreshTokenValues.Hash(request.RefreshToken.Trim()), cancellationToken).ConfigureAwait(false);
        if (current is not null)
            await _store.RevokeFamilyAsync(current.FamilyId, _clock.UtcNow, RefreshTokenValues.Logout, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<int> RevokeAllTokensAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _store is null ? 0 : await _store.RevokeAllForUserAsync(userId, _clock.UtcNow, RefreshTokenValues.Logout, cancellationToken).ConfigureAwait(false);
    }

    private static string? DeviceNameOf(string? deviceName)
    {
        var name = deviceName?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        return name.Length > 100 ? name[..100] : name;
    }
}
