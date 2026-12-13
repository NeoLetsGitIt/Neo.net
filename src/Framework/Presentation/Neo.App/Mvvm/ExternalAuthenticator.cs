namespace Neo.App.Mvvm;

/// <summary>
/// 시스템 브라우저로 외부 로그인(소셜 로그인)을 진행하고, 앱 주소(사용자 지정 URL 스킴)로 돌아온 값을 돌려준다.
/// MAUI 구현은 WebAuthenticator 를 쓴다. 서버(Neo.Identity)는 /account/mobile-login 으로 시작해
/// "{앱 주소}#access_token=...&amp;expires_at=..." 형태로 결과를 넘긴다.
/// </summary>
public interface IExternalAuthenticator
{
    /// <summary>현재 플랫폼에서 지원하는지 (예: MAUI Windows 는 WebAuthenticator 미지원).</summary>
    bool IsSupported { get; }

    /// <summary>로그인 결과 값들 (조각/쿼리 매개변수). 사용자가 취소하면 null.</summary>
    Task<IReadOnlyDictionary<string, string>?> AuthenticateAsync(Uri startUrl, Uri callbackUrl, CancellationToken cancellationToken = default);
}
