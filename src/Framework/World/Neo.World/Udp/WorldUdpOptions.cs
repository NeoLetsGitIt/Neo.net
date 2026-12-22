using System.Net;

namespace Neo.World.Udp;

/// <summary>
/// UDP 이동 채널 — 설정 <c>Neo:World:Udp</c> (docs/MMORPG_SERVER_DESIGN.md §4.3). 이동 입력 · 이동 확인 · 보이는 엔터티의 변화만 UDP 로, 나머지는 TCP.
/// TCP 로 들어온 세션에만 알려 준다 (WebSocket 은 그대로). UDP 가 막혀 있으면 양쪽 모두 TCP 로 돌아간다.
/// </summary>
public sealed class WorldUdpOptions
{
    /// <summary>UDP 를 받을 포트. 0 이면 쓰지 않는다 (기본). TCP 포트와 같은 번호를 써도 된다.</summary>
    public int Port { get; set; }

    /// <summary>받을 주소. 비우면 <see cref="WorldOptions.TcpAddress"/>.</summary>
    public string? Address { get; set; }

    /// <summary>클라이언트에 알려 줄 포트 (NAT · 부하 분산기 뒤에서 다를 때). 0 이면 <see cref="Port"/>. 호스트는 TCP 와 같다.</summary>
    public int PublicPort { get; set; }

    /// <summary>보내기 작업 수 (서명 + 소켓 보내기). 0 = 코어 수 / 4, 1~4.</summary>
    public int Senders { get; set; }

    /// <summary>확인되지 않은 값을 다시 보내기까지. 왕복 시간보다 길게 — 짧으면 같은 값을 헛되이 다시 보낸다.</summary>
    public TimeSpan ResendInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>보낼 것이 없어도 이 간격으로 확인만 담아 보낸다 (NAT 유지 · 살아 있는지 확인).</summary>
    public TimeSpan KeepAlive { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>이 시간 동안 새 확인이 없으면 그 세션은 TCP 로 보낸다. 다시 확인이 오면 UDP 로 돌아온다.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMilliseconds(1500);

    internal void Validate()
    {
        if (Port is < 0 or > 65535 || PublicPort is < 0 or > 65535)
        {
            throw new InvalidOperationException("Neo:World:Udp 의 Port · PublicPort 는 0~65535 이어야 합니다.");
        }

        if (Address is { Length: > 0 } address && !IPAddress.TryParse(address, out _))
        {
            throw new InvalidOperationException("Neo:World:Udp:Address 는 IP 주소이어야 합니다.");
        }

        if (Senders is < 0 or > 64 || ResendInterval <= TimeSpan.Zero || KeepAlive <= TimeSpan.Zero || Timeout <= KeepAlive)
        {
            throw new InvalidOperationException("Neo:World:Udp 의 Senders 는 0~64, ResendInterval · KeepAlive 는 0 보다 크고 Timeout 은 KeepAlive 보다 길어야 합니다.");
        }
    }
}
