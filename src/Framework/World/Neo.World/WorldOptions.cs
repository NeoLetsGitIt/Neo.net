using Neo.World.Protocol;

namespace Neo.World;

/// <summary>존 서버 설정 — 설정 섹션 <c>Neo:World</c>.</summary>
public sealed class WorldOptions
{
    public const string SectionName = "Neo:World";

    /// <summary>
    /// 원시 TCP 를 받을 포트. 0 이면 열지 않는다 (WebSocket 만, 또는 코드에서 <c>ListenNeoWorldTcp</c>).
    /// 주의: Kestrel 은 코드로 Listen 한 주소가 하나라도 있으면 ASPNETCORE_URLS · --urls 를 무시한다 —
    /// HTTP(WebSocket) 주소는 <c>Kestrel:Endpoints</c> 설정이나 코드로 함께 연다.
    /// </summary>
    public int TcpPort { get; set; }

    /// <summary>TCP 를 받을 주소 (기본: 모든 주소).</summary>
    public string TcpAddress { get; set; } = "0.0.0.0";

    /// <summary>원시 TCP 에 TLS 를 씌울 인증서 (PFX). 비우면 평문 — §11-D 는 TLS 를 권한다.</summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>인증서 암호 (비밀 저장소에서).</summary>
    public string? TlsCertificatePassword { get; set; }

    /// <summary>WebSocket 경로 (브라우저 · Unity WebGL · Cocos 웹). 비우면 열지 않는다.</summary>
    public string WebSocketPath { get; set; } = "/world";

    /// <summary>받는 프레임 길이 상한 (메시지 ID + 본문). 넘으면 본문을 받기 전에 끊는다. 클라이언트 → 서버 메시지는 작으므로 기본 4KB.</summary>
    public int MaxInboundFrameLength { get; set; } = 4096;

    /// <summary>세션당 보내지 못하고 쌓인 바이트 상한. 넘으면 느린 클라이언트로 보고 끊는다.</summary>
    public int MaxPendingOutboundBytes { get; set; } = 256 * 1024;

    /// <summary>패킷 속도 제한 (세션당 토큰 버킷).</summary>
    public WorldRateLimitOptions RateLimit { get; set; } = new();

    internal void Validate()
    {
        if (MaxInboundFrameLength is < 2 or > WorldFrame.MaxLength)
        {
            throw new InvalidOperationException($"Neo:World:MaxInboundFrameLength 는 2~{WorldFrame.MaxLength} 이어야 합니다.");
        }

        if (MaxPendingOutboundBytes < WorldFrame.HeaderSize + WorldFrame.MaxBodySize)
        {
            throw new InvalidOperationException($"Neo:World:MaxPendingOutboundBytes 는 최대 프레임({WorldFrame.HeaderSize + WorldFrame.MaxBodySize}) 이상이어야 합니다.");
        }

        if (TcpPort is < 0 or > 65535)
        {
            throw new InvalidOperationException("Neo:World:TcpPort 는 0~65535 이어야 합니다.");
        }
    }
}

/// <summary>
/// 패킷 속도 제한. 메시지 수 · 바이트 두 버킷 중 하나라도 비면 그 메시지를 버리고 위반 점수를 1 올린다.
/// 점수는 초당 1씩 줄고, <see cref="MaxViolations"/> 를 넘으면 끊는다 ("넘으면 버리고, 계속 넘으면 끊는다").
/// </summary>
public sealed class WorldRateLimitOptions
{
    /// <summary>끄기 (부하 테스트 · 내부 도구).</summary>
    public bool Enabled { get; set; } = true;

    public double MessagesPerSecond { get; set; } = 60;

    public double MessageBurst { get; set; } = 120;

    public double BytesPerSecond { get; set; } = 32 * 1024;

    public double ByteBurst { get; set; } = 64 * 1024;

    public double MaxViolations { get; set; } = 20;
}
