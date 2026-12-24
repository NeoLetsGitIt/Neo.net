using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Neo.Economy.Contracts;

namespace Neo.Client.World;

/// <summary>게이트웨이 월드 API 경로 (서버 Neo.World 의 MapNeoWorldCharacterEndpoints · MapNeoWorldEndpoints).</summary>

public static class WorldRoutes
{
    public const string Characters = "api/world/characters";
    public const string Enter = "api/world/enter";

    public static string Character(string characterId) => Characters + "/" + Uri.EscapeDataString(characterId);

    public static string Wallet(string characterId) => Character(characterId) + "/wallet";
}

/// <summary>내 캐릭터 하나.</summary>
public sealed class WorldCharacterDto
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public int MapId { get; set; }

    public int Level { get; set; }

    public long Exp { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public override string ToString() => $"{Name} (Lv {Level}, 맵 {MapId})";
}

/// <summary>캐릭터 만들기 요청.</summary>
public sealed class CreateWorldCharacterRequest
{
    public string Name { get; set; } = "";
}

/// <summary>입장 요청.</summary>
public sealed class WorldEnterRequestDto
{
    public string CharacterId { get; set; } = "";
}

/// <summary>입장권: 붙을 존 서버와 일회용 티켓.</summary>
public sealed class WorldEntryGrantDto
{
    public string Host { get; set; } = "";

    public int Port { get; set; }

    public string? WsUrl { get; set; }

    public string Ticket { get; set; } = "";

    public int MapId { get; set; }

    public int Channel { get; set; }

    public long Instance { get; set; }

    public int ExpiresInSeconds { get; set; }

    /// <summary>TCP(<see cref="Host"/>:<see cref="Port"/>)가 TLS 를 받는다.</summary>
    public bool Tls { get; set; }
}

/// <summary>존 서버 주소 (TCP 호스트 · 포트, 또는 WebSocket URL).</summary>
public readonly struct WorldEndpoint
{
    public WorldEndpoint(string host, int port, string? webSocketUrl)
        : this(host, port, webSocketUrl, tls: false)
    {
    }

    public WorldEndpoint(string host, int port, string? webSocketUrl, bool tls)
    {
        Host = host;
        Port = port;
        WebSocketUrl = string.IsNullOrEmpty(webSocketUrl) ? null : webSocketUrl;
        Tls = tls;
    }

    public string Host { get; }

    public int Port { get; }

    public string? WebSocketUrl { get; }

    /// <summary>TCP 에 TLS 로 붙는다 — 인증서는 <see cref="Host"/> 이름으로 확인한다.</summary>
    public bool Tls { get; }

    public override string ToString() => WebSocketUrl ?? $"{Host}:{Port}";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(WorldCharacterDto))]
[JsonSerializable(typeof(List<WorldCharacterDto>))]
[JsonSerializable(typeof(CreateWorldCharacterRequest))]
[JsonSerializable(typeof(WorldEnterRequestDto))]
[JsonSerializable(typeof(WorldEntryGrantDto))]
[JsonSerializable(typeof(WalletDto))]
internal sealed partial class WorldClientJsonContext : JsonSerializerContext
{
}
