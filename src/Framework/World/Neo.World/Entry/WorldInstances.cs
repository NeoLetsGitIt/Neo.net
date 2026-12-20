namespace Neo.World.Entry;

/// <summary>인스턴스 존 설정 (<c>Neo:World:Instances</c>).</summary>
public sealed class WorldInstanceOptions
{
    /// <summary>플레이어가 모두 나간 인스턴스를 이만큼 기다렸다가 닫는다 (그 안에 돌아오면 같은 인스턴스).</summary>
    public TimeSpan EmptyTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 인스턴스 주인(파티 · 사람) → 인스턴스 기록의 임대. 띄운 서버가 살아 있는 동안 갱신하고,
    /// 서버가 사라지면 이 시간 뒤에 풀려 다음 입장이 새로 만든다.
    /// </summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(30);

    internal void Validate()
    {
        if (EmptyTimeout < TimeSpan.Zero || Lease <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Neo:World:Instances 를 확인하세요: EmptyTimeout ≥ 0, Lease > 0.");
        }
    }
}

/// <summary>인스턴스 하나: 어느 맵의 몇 번이 어느 서버에.</summary>
public sealed record WorldInstanceClaim(ushort MapId, uint Instance, string ServerId);

/// <summary>
/// 인스턴스 주인 → 인스턴스 (<c>world:instance:{owner}:{map}</c>). 주인은 <c>party:{파티 ID}</c> · <c>user:{사용자 ID}</c>.
/// 기본은 메모리(<see cref="InMemoryWorldBackplane"/>), 여러 대는 Redis(<see cref="RedisWorldBackplane"/>). 모든 쓰기는 원자적이다.
/// </summary>
public interface IWorldInstanceStore
{
    Task<WorldInstanceClaim?> GetInstanceAsync(string owner, ushort mapId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 인스턴스를 기록한다. <paramref name="replacing"/> 이 0 이면 비어 있을 때만, 아니면 지금 기록이 그 번호일 때만 (사라진 서버의 것을 바꾼다).
    /// 결과는 그 뒤에 저장된 기록 — 다른 쪽이 먼저 썼으면 그것.
    /// </summary>
    Task<WorldInstanceClaim?> ClaimInstanceAsync(string owner, WorldInstanceClaim claim, uint replacing, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>임대를 늘린다 (기록이 그 번호일 때만). 없으면 false.</summary>
    Task<bool> RenewInstanceAsync(string owner, ushort mapId, uint instance, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>기록을 지운다 (그 번호일 때만 — 인스턴스를 닫을 때).</summary>
    Task ReleaseInstanceAsync(string owner, ushort mapId, uint instance, CancellationToken cancellationToken = default);
}
