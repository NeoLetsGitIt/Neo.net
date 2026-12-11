using Neo.Realtime;

namespace Neo.Heroes.Web.Realtime;

/// <summary>
/// Heroes 실시간 허브 (/hubs/heroes, 로그인 필요). 서버 → 클라이언트 알림(heroes.registered)은 애플리케이션의 PushHeroRegistered 가
/// IRealtimeNotifier 로 보낸다. 프레즌스·중복 접속 정책은 NeoHub 가 처리한다 (Neo:Realtime:DuplicateConnections).
/// 클라이언트가 부르는 메서드가 필요해지면 여기에 추가한다.
/// </summary>
public sealed class HeroesHub : NeoHub
{
    /// <summary>다른 사용자가 접속해 있는지 (예: 친구 목록 표시).</summary>
    public Task<bool> IsOnline(string userId) => Presence.IsOnlineAsync(userId);
}
