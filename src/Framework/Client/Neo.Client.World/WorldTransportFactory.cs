using System;

namespace Neo.Client.World;

/// <summary>연결 설정 · 서버가 알려 준 주소로 쓸 전송을 고른다.</summary>
internal static class WorldTransportFactory
{
    /// <summary>엔드포인트에 맞는 전송. <see cref="WorldConnectionOptions.RequireTls"/> 인데 암호화되지 않으면 null.</summary>
    public static IWorldTransport? Create(WorldConnectionOptions options, WorldEndpoint endpoint, out string address)
    {
        address = endpoint.ToString(); // 오류 문구에 쓸, 실제로 붙는 주소
        if (options.TransportFactory?.Invoke(endpoint) is { } custom)
        {
            return custom;
        }

        var webSocket = options.PreferWebSocket && endpoint.WebSocketUrl is not null;
        var encrypted = webSocket ? endpoint.WebSocketUrl!.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) : endpoint.Tls;
        address = webSocket ? endpoint.WebSocketUrl! : $"{endpoint.Host}:{endpoint.Port}";
        if (options.RequireTls && !encrypted)
        {
            return null;
        }

        return webSocket ? new WebSocketWorldTransport() : new TcpWorldTransport(options.TlsPinnedCertificates);
    }
}
