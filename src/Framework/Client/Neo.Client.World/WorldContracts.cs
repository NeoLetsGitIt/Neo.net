using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Neo.Economy.Contracts;

namespace Neo.Client.World;

/// <summary>게이트웨이 월드 API 경로 (서버 Neo.World 의 MapNeoWorldCharacterEndpoints · MapNeoWorldEndpoints).</summary>
/// <summary>채팅 채널 (서버 Neo.World.Chat.ChatChannels 와 같은 값).</summary>
public static class WorldChatChannels
{
    /// <summary>주변 — 말한 사람의 시야 반경 안.</summary>
    public const byte Say = 1;

    /// <summary>존 전체.</summary>
    public const byte Zone = 2;

    /// <summary>귓속말 (캐릭터 이름, 다른 존 서버도).</summary>
    public const byte Whisper = 3;

    /// <summary>파티 — 다른 서버의 파티원에게도 간다. 파티가 없으면 <see cref="WorldChatResultCodes.NoParty"/> 로 거절된다.</summary>
    public const byte Party = 4;

    /// <summary>길드 — 다른 서버의 길드원에게도 간다. 길드가 없으면 <see cref="WorldChatResultCodes.NoGuild"/> 로 거절된다.</summary>
    public const byte Guild = 5;
}

/// <summary>채팅 거절 사유 (<c>ChatResult.Code</c>, 서버 Neo.World.Chat.ChatResultCodes 와 같은 값).</summary>
public static class WorldChatResultCodes
{
    public const byte Empty = 1;
    public const byte TooLong = 2;
    public const byte RateLimited = 3;
    public const byte Blocked = 4;
    public const byte TargetNotFound = 5;
    public const byte Unsupported = 6;
    public const byte NotInZone = 7;

    /// <summary>파티 채널인데 파티가 없다.</summary>
    public const byte NoParty = 8;

    /// <summary>길드 채널인데 길드가 없다.</summary>
    public const byte NoGuild = 9;
}

public static class WorldRoutes
{
    public const string Characters = "api/world/characters";
    public const string Enter = "api/world/enter";

    public static string Character(string characterId) => Characters + "/" + Uri.EscapeDataString(characterId);

    public static string Wallet(string characterId) => Character(characterId) + "/wallet";
}

/// <summary>캐릭터 API 오류 코드 (<see cref="ApiError.Code"/>).</summary>
public static class WorldErrorCodes
{
    public const string NameTaken = "world.name_taken";
    public const string CharacterLimit = "world.character_limit";
    public const string CharacterOnline = "world.character_online";

    /// <summary>길드에 있는 캐릭터는 지울 수 없다 (먼저 떠난다).</summary>
    public const string CharacterInGuild = "world.character_in_guild";

    /// <summary>받지 않은 우편 첨부가 있는 캐릭터는 지울 수 없다 (먼저 받는다).</summary>
    public const string CharacterHasMail = "world.character_has_mail";

    /// <summary>열린 경매에 올렸거나 최고 입찰자인 캐릭터는 지울 수 없다 (끝난 뒤에).</summary>
    public const string CharacterInAuction = "world.character_in_auction";
    public const string CharacterNotFound = "world.character_not_found";
    public const string NoServer = "world.no_server";

    /// <summary>존 서버가 입장을 거절했다 — <see cref="ApiError.Message"/> 에 EnterResult 코드.</summary>
    public const string EnterRejected = "world.enter_rejected";

    /// <summary>존 서버에 붙지 못했다 (연결 · 시간 초과).</summary>
    public const string ConnectFailed = "world.connect_failed";

    /// <summary>존 서버와 안전하게 연결하지 못했다: 인증서를 믿을 수 없거나(이름 · 만료 · 발급자 · 지문), <see cref="WorldConnectionOptions.RequireTls"/> 인데 서버가 평문이다.</summary>
    public const string TlsFailed = "world.tls_failed";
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
