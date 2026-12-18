using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.Identity;

/// <summary>표시 이름 규칙: Neo:Identity:DisplayName. 게스트 로그인의 표시 이름 · <c>PUT api/account/me/display-name</c> 에 쓴다.</summary>
public sealed class DisplayNameOptions
{
    /// <summary>최소 길이 (글자 — 한글 · 이모지도 한 글자). 기본 2.</summary>
    public int MinLength { get; set; } = 2;

    /// <summary>최대 길이. 기본 20.</summary>
    public int MaxLength { get; set; } = 20;

    /// <summary>
    /// 허용 글자 (정규식, 이름 전체에 맞아야 한다). 기본: 글자(모든 언어) · 숫자 · 공백 · '_' · '-' · '.'.
    /// 앞뒤 공백은 잘라 내고, 연속 공백 · 제어 문자는 기본 패턴이 막는다.
    /// </summary>
    public string AllowedPattern { get; set; } = @"^[\p{L}\p{N}_\-.]+( [\p{L}\p{N}_\-.]+)*$";

    /// <summary>다른 사용자와 같은 이름(대소문자 무시)을 막는다. 기본 false — 게임은 보통 이름 대신 ID 로 구분한다.</summary>
    public bool RequireUnique { get; set; }

    /// <summary>이름을 바꾼 뒤 다시 바꿀 수 있을 때까지 (0 = 제한 없음). 기본 0.</summary>
    public TimeSpan ChangeCooldown { get; set; } = TimeSpan.Zero;
}

/// <summary>
/// 표시 이름 필터 — 금칙어 · 예약어 등 게임 고유 규칙. DI 에 등록하면 길이 · 글자 검사를 통과한 이름마다 불린다.
/// 거절하려면 사용자에게 보일 사유(<see cref="NeoText"/> 키 또는 문장)를, 허락하면 null 을 돌려준다.
/// </summary>
public interface IDisplayNameFilter
{
    ValueTask<string?> CheckAsync(string displayName, string? userId, CancellationToken cancellationToken);
}

public sealed partial class AccountService<TUser>
{
    private const string DisplayNameChangedClaim = "neo:display_name_changed";

    public async Task<Result<UserDto>> ChangeDisplayNameAsync(string userId, ChangeDisplayNameRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<UserDto>(AccountErrors.NotFound());

        var checkedName = await CheckDisplayNameAsync(request.DisplayName, user.Id, nameof(ChangeDisplayNameRequest.DisplayName), cancellationToken).ConfigureAwait(false);
        if (checkedName.IsFailure) return Result.Failure<UserDto>(checkedName.Error);
        var name = checkedName.Value;
        if (string.Equals(user.DisplayName, name, StringComparison.Ordinal)) return Result.Success(await ToDtoAsync(user).ConfigureAwait(false));

        var cooldown = _options.DisplayName.ChangeCooldown;
        var claims = cooldown > TimeSpan.Zero ? await _users.GetClaimsAsync(user).ConfigureAwait(false) : null;
        var last = claims?.FirstOrDefault(c => c.Type == DisplayNameChangedClaim);
        if (last is not null && DateTimeOffset.TryParse(last.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && _clock.UtcNow - at < cooldown)
        {
            var wait = cooldown - (_clock.UtcNow - at);
            return Result.Failure<UserDto>(Error.Conflict("account.display_name_cooldown", NeoText.Get("account.display_name_cooldown", (int)Math.Ceiling(wait.TotalMinutes))));
        }

        user.DisplayName = name;
        var updated = await _users.UpdateAsync(user).ConfigureAwait(false);
        if (!updated.Succeeded) return Result.Failure<UserDto>(ToError(updated));

        if (cooldown > TimeSpan.Zero)
        {
            var now = new System.Security.Claims.Claim(DisplayNameChangedClaim, _clock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (last is null) await _users.AddClaimAsync(user, now).ConfigureAwait(false);
            else await _users.ReplaceClaimAsync(user, last, now).ConfigureAwait(false);
        }

        _logger.LogInformation("표시 이름 변경: {UserId}", user.Id);
        return Result.Success(await ToDtoAsync(user).ConfigureAwait(false));
    }

    /// <summary>표시 이름을 다듬고(앞뒤 공백) 규칙 · 필터 · 고유성을 확인한다. 실패는 필드 <paramref name="field"/> 의 검증 오류 (고유성은 409).</summary>
    internal async Task<Result<string>> CheckDisplayNameAsync(string? displayName, string? userId, string field, CancellationToken cancellationToken)
    {
        var rules = _options.DisplayName;
        var name = (displayName ?? string.Empty).Trim();
        var length = new StringInfo(name).LengthInTextElements;

        string? reason = null;
        if (length < rules.MinLength || length > rules.MaxLength) reason = NeoText.Get("account.display_name_length", rules.MinLength, rules.MaxLength);
        else if (!Regex.IsMatch(name, rules.AllowedPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) reason = NeoText.Get("account.display_name_invalid");
        else if (_services.GetService<IDisplayNameFilter>() is { } filter && await filter.CheckAsync(name, userId, cancellationToken).ConfigureAwait(false) is { } rejected)
            reason = NeoText.Get(rejected);   // 키가 없으면 문장 그대로

        if (reason is not null)
            return Result.Failure<string>(Error.Validation(NeoText.Get("neo.error.validation"), new Dictionary<string, string[]> { [field] = new[] { reason } }));

        if (rules.RequireUnique)
        {
            var upper = name.ToUpperInvariant();
            var taken = await _users.Users.AnyAsync(u => u.Id != userId && u.DisplayName != null && u.DisplayName.ToUpper() == upper, cancellationToken).ConfigureAwait(false);
            if (taken) return Result.Failure<string>(Error.Conflict("account.display_name_taken", NeoText.Get("account.display_name_taken")));
        }

        return Result.Success(name);
    }
}
