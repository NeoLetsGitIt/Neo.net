namespace Neo.World.Party;

/// <summary>
/// 파티 (M7, docs/MMORPG_SERVER_DESIGN.md §10): 존 서버 여러 대에 걸친 2~<see cref="WorldPartyOptions.MaxMembers"/> 명.
/// 원본은 파티 저장소(<see cref="IWorldPartyStore"/> — 메모리 · Redis), 바꿀 때마다 버전을 올리고(낙관적 잠금) 모든 존 서버에 알린다 (백플레인 메시지).
/// </summary>
public sealed class WorldParty
{
    public string PartyId { get; set; } = "";

    /// <summary>바꿀 때마다 1씩 오른다 — 저장소는 같은 버전 위에서만 바꾼다 (동시에 바꾸면 한쪽이 다시 읽고 다시 한다).</summary>
    public long Version { get; set; }

    /// <summary>파티장 사용자 ID.</summary>
    public string LeaderId { get; set; } = "";

    /// <summary><see cref="PartyLootRules"/>.</summary>
    public byte LootRule { get; set; } = PartyLootRules.FreeForAll;

    /// <summary>들어온 순서 (파티장이 떠나면 다음 사람이 파티장).</summary>
    public List<WorldPartyMember> Members { get; set; } = [];

    /// <summary>파티 인스턴스 (맵마다 하나 — 파티장이 처음 들어갈 때 만든다).</summary>
    public List<WorldPartyInstance> Instances { get; set; } = [];

    public WorldPartyMember? Member(string userId) => Members.Find(m => m.UserId == userId);

    public WorldPartyMember? MemberByCharacter(string characterId) => Members.Find(m => m.CharacterId == characterId);

    public WorldParty Copy() => new()
    {
        PartyId = PartyId,
        Version = Version,
        LeaderId = LeaderId,
        LootRule = LootRule,
        Members = [.. Members],
        Instances = [.. Instances],
    };
}

/// <summary>파티원 한 명.</summary>
public sealed record WorldPartyMember(string UserId, string CharacterId, string Name);

/// <summary>파티 인스턴스: 맵 · 인스턴스 번호 · 그 존이 있는 서버.</summary>
public sealed record WorldPartyInstance(ushort MapId, uint Instance, string ServerId);

/// <summary>받은 초대 (저장소 <c>party-invite:{받는 사용자}:{보낸 캐릭터}</c>, <see cref="WorldPartyOptions.InviteLifetime"/> 동안 · 한 번만).</summary>
public sealed record WorldPartyInvite(string FromUserId, string FromCharacterId, string FromName);

/// <summary>저장소에 쓴 결과.</summary>
public enum PartyWriteResult
{
    /// <summary>그 사이 다른 쪽이 바꿨다 — 다시 읽고 다시 한다.</summary>
    Conflict = 0,

    Ok = 1,

    /// <summary>들어올 사람이 이미 다른 파티에 있다.</summary>
    Taken = -1,
}

/// <summary>분배 규칙 (<c>PartyState.lootRule</c>).</summary>
public static class PartyLootRules
{
    /// <summary>자유: 잡은 사람이 골드 · 아이템을 모두 갖는다.</summary>
    public const byte FreeForAll = 1;

    /// <summary>순서대로: 골드는 나누고, 아이템은 근처 파티원에게 차례로.</summary>
    public const byte RoundRobin = 2;

    public static bool IsValid(byte rule) => rule is FreeForAll or RoundRobin;
}

/// <summary><c>PartyResult.action</c>.</summary>
public static class PartyActions
{
    public const byte Invite = 1;
    public const byte Respond = 2;
    public const byte Leave = 3;
    public const byte Kick = 4;
    public const byte Promote = 5;
    public const byte LootRule = 6;

    /// <summary>파티 인스턴스 입장 (출구).</summary>
    public const byte Instance = 7;
}

/// <summary><c>PartyResult.code</c>.</summary>
public static class PartyResultCodes
{
    public const byte Ok = 0;

    /// <summary>그 이름 · ID 의 캐릭터가 없다 (접속 안 함 · 파티에 없음).</summary>
    public const byte NotFound = 1;

    /// <summary>상대가 이미 파티에 있다.</summary>
    public const byte AlreadyInParty = 2;

    public const byte Full = 3;

    public const byte NotLeader = 4;

    /// <summary>초대가 없거나 끝났다.</summary>
    public const byte NoInvite = 5;

    public const byte NotInParty = 6;

    /// <summary>상대가 초대를 거절했다 (초대한 사람에게 가는 알림).</summary>
    public const byte Declined = 7;

    /// <summary>자기 자신.</summary>
    public const byte Self = 8;

    /// <summary>저장소가 바쁘다 · 응답이 없다 — 다시.</summary>
    public const byte Busy = 9;

    public const byte InvalidRule = 10;

    /// <summary>인스턴스: 파티가 있어야 들어간다.</summary>
    public const byte NeedParty = 11;

    /// <summary>인스턴스: 파티장이 먼저 들어가야 한다.</summary>
    public const byte LeaderFirst = 12;

    /// <summary>인스턴스: 레벨이 모자란다.</summary>
    public const byte LevelTooLow = 13;

    /// <summary>인스턴스: 정원이 찼다.</summary>
    public const byte InstanceFull = 14;

    /// <summary>인스턴스를 띄울 서버가 없다.</summary>
    public const byte NoServer = 15;
}

/// <summary>파티 설정 (<c>Neo:World:Party</c>).</summary>
public sealed class WorldPartyOptions
{
    /// <summary>파티 정원 (파티장 포함).</summary>
    public int MaxMembers { get; set; } = 5;

    /// <summary>초대가 남아 있는 시간.</summary>
    public TimeSpan InviteLifetime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>다른 서버에 초대를 물을 때 기다리는 시간.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>파티원 위치 · HP (<c>PartyVitals</c>) 를 보내는 간격.</summary>
    public TimeSpan VitalsInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>경험치 · 분배를 나누는 거리 (m, 잡은 몬스터에서) — 같은 존 · 살아 있는 파티원만.</summary>
    public float ShareRadius { get; set; } = 50;

    /// <summary>파티원 한 명이 늘 때마다 더하는 경험치 비율 (0.1 = 2명이면 합 110%, 3명이면 120%).</summary>
    public double ExpBonusPerMember { get; set; } = 0.1;

    /// <summary>새 파티의 분배 규칙 (<see cref="PartyLootRules"/>).</summary>
    public byte DefaultLootRule { get; set; } = PartyLootRules.FreeForAll;

    internal void Validate()
    {
        if (MaxMembers is < 2 or > 40 || InviteLifetime <= TimeSpan.Zero || RequestTimeout <= TimeSpan.Zero || VitalsInterval <= TimeSpan.Zero
            || ShareRadius < 0 || ExpBonusPerMember < 0 || !PartyLootRules.IsValid(DefaultLootRule))
        {
            throw new InvalidOperationException("Neo:World:Party 를 확인하세요: MaxMembers 2~40, InviteLifetime · RequestTimeout · VitalsInterval > 0, ShareRadius · ExpBonusPerMember ≥ 0, DefaultLootRule 1 · 2.");
        }
    }
}

/// <summary>
/// 파티 저장소 — 파티 · 사용자 → 파티 색인 · 초대. 기본은 메모리(<see cref="Entry.InMemoryWorldBackplane"/>), 여러 대는 Redis(<see cref="Entry.RedisWorldBackplane"/>).
/// 모든 쓰기는 원자적이다: 같은 버전 위에서만 바꾸고, 들어오는 사람의 색인이 비어 있을 때만 넣는다 (두 파티에 동시에 들어가지 않는다).
/// </summary>
public interface IWorldPartyStore
{
    Task<WorldParty?> GetPartyAsync(string partyId, CancellationToken cancellationToken = default);

    /// <summary>이 사용자가 있는 파티 ID (없으면 null).</summary>
    Task<string?> FindPartyAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 파티를 쓴다. <paramref name="expectedVersion"/> 은 지금 저장된 버전 (새 파티는 0 — 없어야 한다), <paramref name="party"/> 의 버전은 그보다 1 커야 한다.
    /// <paramref name="joined"/> 의 색인을 이 파티로(비어 있어야 한다), <paramref name="left"/> 의 색인을 지운다(이 파티를 가리킬 때만).
    /// </summary>
    Task<PartyWriteResult> WritePartyAsync(WorldParty party, long expectedVersion, IReadOnlyCollection<string> joined, IReadOnlyCollection<string> left, CancellationToken cancellationToken = default);

    /// <summary>파티를 지운다 (해산) — 버전이 같을 때만, 구성원 색인도.</summary>
    Task<bool> DeletePartyAsync(string partyId, long expectedVersion, IReadOnlyCollection<string> members, CancellationToken cancellationToken = default);

    Task StoreInviteAsync(string toUserId, WorldPartyInvite invite, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>초대를 꺼내며 지운다 (한 번만). 없거나 끝났으면 null.</summary>
    Task<WorldPartyInvite?> TakeInviteAsync(string toUserId, string fromCharacterId, CancellationToken cancellationToken = default);
}
