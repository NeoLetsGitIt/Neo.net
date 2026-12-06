namespace Neo.Core.Abstractions;

/// <summary>현재 시각 제공자. 테스트에서 시간을 고정하기 위해 DateTime.UtcNow 대신 사용한다.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}

/// <summary>현재 요청/세션의 사용자 정보. 웹에서는 HttpContext 기반 구현으로 교체된다.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    string? UserId { get; }
    string? UserName { get; }
    IReadOnlyCollection<string> Roles { get; }
    bool IsInRole(string role);
}

public sealed class AnonymousCurrentUser : ICurrentUser
{
    public bool IsAuthenticated => false;
    public string? UserId => null;
    public string? UserName => null;
    public IReadOnlyCollection<string> Roles => Array.Empty<string>();
    public bool IsInRole(string role) => false;
}
