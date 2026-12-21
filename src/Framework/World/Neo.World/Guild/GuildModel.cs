using System.Text.RegularExpressions;

namespace Neo.World.Guild;

/// <summary>
/// 길드 (M9, docs/MMORPG_SERVER_DESIGN.md §10): 캐릭터 여럿이 오래 함께하는 모임 — 파티와 달리 DB 에 남는다 (<see cref="IWorldGuildStore"/>).
/// 바꿀 때마다 <see cref="Version"/> 을 올린다 (저장소는 같은 버전 위에서만 쓴다 — 서버 여러 대가 동시에 바꿔도 한쪽만, 다른 쪽은 다시 읽고 다시).
/// </summary>
public sealed class WorldGuild
{
    public string GuildId { get; set; } = "";

    public string Name { get; set; } = "";

    public long Version { get; set; }

    /// <summary>들어온 순서.</summary>
    public List<WorldGuildMember> Members { get; set; } = [];

    public WorldGuildMember? Member(string characterId) => Members.Find(m => m.CharacterId == characterId);

    public WorldGuildMember? Master => Members.Find(m => m.Rank == GuildRanks.Master);

    public WorldGuild Copy() => new() { GuildId = GuildId, Name = Name, Version = Version, Members = [.. Members] };

    /// <summary>원장의 길드 금고 소유자 ID.</summary>
    public static string BankOwner(string guildId) => "guild:" + guildId;
}

/// <summary>길드원 한 명 (캐릭터 — 한 캐릭터는 길드 하나에만).</summary>
public sealed record WorldGuildMember(string CharacterId, string UserId, string Name, byte Rank);

/// <summary>등급 (<c>GuildMemberInfo.rank</c>) — 숫자가 작을수록 높다.</summary>
public static class GuildRanks
{
    public const byte Master = 1;
    public const byte Officer = 2;
    public const byte Member = 3;

    public static bool IsValid(byte rank) => rank is Master or Officer or Member;
}

/// <summary><c>GuildResult.action</c>.</summary>
public static class GuildActions
{
    public const byte Create = 1;
    public const byte Invite = 2;
    public const byte Respond = 3;
    public const byte Leave = 4;
    public const byte Kick = 5;
    public const byte SetRank = 6;
    public const byte Transfer = 7;
    public const byte Disband = 8;
    public const byte Deposit = 9;
    public const byte Withdraw = 10;
}

/// <summary><c>GuildResult.code</c>.</summary>
public static class GuildResultCodes
{
    public const byte Ok = 0;

    /// <summary>그 이름 · ID 의 캐릭터가 없다 (접속 안 함 · 길드에 없음).</summary>
    public const byte NotFound = 1;

    /// <summary>(나 · 상대가) 이미 길드에 있다.</summary>
    public const byte AlreadyInGuild = 2;

    public const byte NotInGuild = 3;

    /// <summary>등급이 모자란다.</summary>
    public const byte NoPermission = 4;

    public const byte Full = 5;

    /// <summary>초대가 없거나 끝났다.</summary>
    public const byte NoInvite = 6;

    /// <summary>상대가 초대를 거절했다 (초대한 사람에게 가는 알림).</summary>
    public const byte Declined = 7;

    public const byte Self = 8;

    /// <summary>저장소 · 원장이 바쁘다 · 응답이 없다 — 다시.</summary>
    public const byte Busy = 9;

    public const byte NameTaken = 10;

    public const byte InvalidName = 11;

    /// <summary>골드가 모자란다 (만들기 비용 · 넣기 · 금고에서 꺼내기).</summary>
    public const byte NotEnoughGold = 12;

    public const byte InvalidRank = 13;

    /// <summary>길드장은 다른 길드원이 있으면 떠날 수 없다 — 먼저 넘긴다.</summary>
    public const byte MasterMustTransfer = 14;

    /// <summary>해산하려면 금고가 비어 있어야 한다.</summary>
    public const byte BankNotEmpty = 15;

    /// <summary>이 서버는 길드를 쓰지 않는다 (저장 · 원장 · 길드 저장소 없음).</summary>
    public const byte Unavailable = 16;

    /// <summary>가방(원장)을 아직 읽는 중.</summary>
    public const byte Loading = 17;

    /// <summary>0 골드 등.</summary>
    public const byte InvalidAmount = 18;
}

/// <summary>저장소에 쓴 결과.</summary>
public enum GuildWriteResult
{
    /// <summary>그 사이 다른 쪽이 바꿨다 — 다시 읽고 다시 한다.</summary>
    Conflict = 0,

    Ok = 1,

    /// <summary>들어올 캐릭터가 이미 다른 길드에 있다.</summary>
    Taken = -1,
}

/// <summary>만들기 결과.</summary>
public enum GuildCreateResult
{
    Created = 0,
    NameTaken = 1,

    /// <summary>길드장이 될 캐릭터가 이미 길드에 있다.</summary>
    AlreadyInGuild = 2,
}

/// <summary>
/// 길드 저장소 — 길드 · 길드원 (DB: <c>NeoWorldGuilds</c> · <c>NeoWorldGuildMembers</c>, <see cref="EfGuildStore{TContext}"/>).
/// 모든 쓰기는 원자적이다: 같은 버전 위에서만 바꾸고, 한 캐릭터는 길드 하나에만 (길드원 테이블의 키가 캐릭터 ID).
/// </summary>
public interface IWorldGuildStore
{
    /// <summary>새 길드 (버전 1, 길드원 = 길드장 하나). 이름은 대소문자를 무시하고 고유.</summary>
    Task<GuildCreateResult> CreateAsync(WorldGuild guild, CancellationToken cancellationToken = default);

    Task<WorldGuild?> GetAsync(string guildId, CancellationToken cancellationToken = default);

    /// <summary>이 캐릭터가 있는 길드 ID (없으면 null).</summary>
    Task<string?> FindAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 길드를 쓴다 (길드원을 더하고 · 빼고 · 등급을 바꾼다). <paramref name="expectedVersion"/> 은 지금 저장된 버전, <paramref name="guild"/> 의 버전은 그보다 1 커야 한다.
    /// 더해지는 캐릭터가 다른 길드에 있으면 <see cref="GuildWriteResult.Taken"/>.
    /// </summary>
    Task<GuildWriteResult> WriteAsync(WorldGuild guild, long expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>길드를 지운다 (해산) — 버전이 같을 때만, 길드원도.</summary>
    Task<bool> DeleteAsync(string guildId, long expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>길드 설정 (<c>Neo:World:Guild</c>).</summary>
public sealed partial class WorldGuildOptions
{
    /// <summary>만드는 비용 (골드, 원장에서 — 0 이면 무료).</summary>
    public long CreateCost { get; set; } = 100;

    public int NameMinLength { get; set; } = 2;

    public int NameMaxLength { get; set; } = 16;

    /// <summary>정원 (길드장 포함).</summary>
    public int MaxMembers { get; set; } = 50;

    /// <summary>이 등급 이상이 초대할 수 있다 (기본 간부).</summary>
    public byte InviteRank { get; set; } = GuildRanks.Officer;

    /// <summary>이 등급 이상이 금고에서 꺼낼 수 있다 (기본 간부). 넣기는 누구나.</summary>
    public byte WithdrawRank { get; set; } = GuildRanks.Officer;

    /// <summary>초대가 남아 있는 시간 (받은 사람의 서버 메모리에).</summary>
    public TimeSpan InviteLifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>다른 서버에 초대를 물을 때 기다리는 시간.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>원장 작업(만들기 비용 · 넣기 · 꺼내기)을 응답을 못 받았을 때 같은 참조 ID 로 다시 보내는 횟수.</summary>
    public int LedgerAttempts { get; set; } = 3;

    internal void Validate()
    {
        if (CreateCost < 0 || NameMinLength < 1 || NameMaxLength < NameMinLength || NameMaxLength > GuildStoreModel.NameMaxLength
            || MaxMembers is < 2 or > 500 || !GuildRanks.IsValid(InviteRank) || !GuildRanks.IsValid(WithdrawRank)
            || InviteLifetime <= TimeSpan.Zero || RequestTimeout <= TimeSpan.Zero || LedgerAttempts < 1)
        {
            throw new InvalidOperationException($"Neo:World:Guild 를 확인하세요: CreateCost ≥ 0, 1 ≤ NameMinLength ≤ NameMaxLength ≤ {GuildStoreModel.NameMaxLength}, MaxMembers 2~500, InviteRank · WithdrawRank 1~3, InviteLifetime · RequestTimeout > 0, LedgerAttempts ≥ 1.");
        }
    }

    /// <summary>이름 규칙: 글자(한글 포함) · 숫자 · '_' · 공백(앞뒤 · 겹침 없이), 길이 범위 안.</summary>
    public bool IsValidName(string? name)
        => name is not null && name.Length >= NameMinLength && name.Length <= NameMaxLength && NamePattern().IsMatch(name);

    [GeneratedRegex(@"^[\p{L}\p{N}_]+( [\p{L}\p{N}_]+)*$")]
    private static partial Regex NamePattern();
}
