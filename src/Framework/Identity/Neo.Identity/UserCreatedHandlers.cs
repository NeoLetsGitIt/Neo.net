namespace Neo.Identity;

/// <summary>막 가입한 회원 (이메일 가입 · 외부 로그인 가입).</summary>
public sealed record NeoUserCreated(string UserId, string? Email, string? DisplayName);

/// <summary>
/// 회원 가입 직후 훅 — 사용자마다 처음 데이터(기본 목록 · 설정 행)를 만들 때 쓴다. DI 에 여러 개 등록할 수 있다 (등록 순서대로 부른다).
/// <para>
/// 새 회원의 소유자 범위(<c>IOwnerScope.As(userId)</c>) 안에서 불리므로 생성 저장소의 추가가 그 회원의 행이 된다 (아직 로그인 전이어도).
/// 훅이 던진 예외는 로그에 남기고 가입은 그대로 성공한다.
/// </para>
/// <code>
/// services.AddScoped&lt;INeoUserCreatedHandler, CreateDefaultTodoList&gt;();
/// </code>
/// </summary>
public interface INeoUserCreatedHandler
{
    Task OnUserCreatedAsync(NeoUserCreated user, CancellationToken cancellationToken);
}
