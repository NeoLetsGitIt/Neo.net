using System.Net;
using System.Net.Sockets;

namespace Neo.Tests.Shared;

/// <summary>
/// 테스트 서버가 열 빈 포트 (필요한 테스트 프로젝트가 링크해 쓴다). OS 가 고르게 하면(포트 0) 서버가 열기 전에
/// 다른 테스트의 나가는 연결이 그 번호를 가져가 "address already in use" 로 가끔 실패한다.
/// 나가는 연결이 쓰지 않는 범위(Linux 32768 · Windows 49152 아래)에서 차례로 고르고, 한 프로세스에서는 같은 번호를 두 번 주지 않는다.
/// </summary>
internal static class FreePorts
{
    private const int Last = 32_000;

    // 테스트 프로세스 여럿이 함께 돌므로 시작 번호를 흩어 둔다
    private static int s_last = Random.Shared.Next(20_000, 30_000);

    public static int Tcp() => Next(SocketType.Stream, ProtocolType.Tcp);

    public static int Udp() => Next(SocketType.Dgram, ProtocolType.Udp);

    private static int Next(SocketType type, ProtocolType protocol)
    {
        while (true)
        {
            var port = Interlocked.Increment(ref s_last);
            if (port > Last)
            {
                throw new InvalidOperationException($"테스트에 쓸 빈 포트가 없습니다 (~{Last}).");
            }

            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, type, protocol);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                return port;
            }
            catch (SocketException)
            {
                // 쓰는 중이거나 막힌 번호 — 다음으로
            }
        }
    }
}
