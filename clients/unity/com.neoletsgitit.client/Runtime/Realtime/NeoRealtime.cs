// 엔진 검증: Unity 6 (6000.0.64f1) Standalone · WebGL 빌드에서 실제 서버로 확인했다.
#nullable enable
using Neo.Client.Realtime;

namespace Neo.Client.Unity
{
    /// <summary>
    /// 플랫폼에 맞는 실시간 연결을 만든다 — WebGL 빌드는 브라우저 SignalR(JS) 브리지, 그 밖(에디터 · 모바일 · 데스크톱)은 SignalR .NET 클라이언트.
    /// 게임 코드는 <see cref="INeoRealtimeConnection"/> 로만 다루면 두 경우가 같다.
    /// </summary>
    /// <example>
    /// INeoRealtimeConnection hub = NeoRealtime.Create(neo, "/hubs/heroes");
    /// hub.On&lt;HeroRegistered&gt;("heroes.registered", m =&gt; ShowToast(m.HeroName));
    /// hub.Kicked += reason =&gt; ShowLoggedInElsewhere();
    /// var started = await hub.StartAsync();
    /// </example>
    public static class NeoRealtime
    {
        public static INeoRealtimeConnection Create(NeoClient client, string hubPath, NeoRealtimeOptions? options = null)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return new NeoWebGLRealtimeConnection(client, hubPath, options);
#else
            return new NeoRealtimeConnection(client, hubPath, options);
#endif
        }
    }
}
