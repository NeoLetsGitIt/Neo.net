using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Neo.World.Protocol;

namespace Neo.World.Characters;

/// <summary>
/// 캐릭터 (§7 "캐릭터 진행") — 테이블 <c>NeoWorldCharacters</c>. 위치 · 레벨 · 경험치와 진행(퀘스트 · 스킬 · 장비 착용 · 귀속 인벤토리)을 갖는다.
/// 거래할 수 있는 아이템 · 골드는 여기 두지 않는다 — <c>Neo.Economy</c> 원장(소유자 = 캐릭터 ID)이 정본이다 (§11-E).
/// <see cref="Version"/> 은 낙관적 동시성 토큰: 저장할 때 읽은 버전과 같아야 쓰고 1 올린다.
/// </summary>
public sealed class NeoWorldCharacter
{
    public Guid Id { get; set; }

    /// <summary>소유 계정 (회원 ID).</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>표시 이름 (월드 전체에서 고유 — <see cref="NormalizedName"/>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>대소문자를 무시한 고유 이름 (대문자, 고유 인덱스). DB 엔진마다 다른 문자열 비교 규칙에 기대지 않으려고 따로 둔다.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public int MapId { get; set; }

    public float X { get; set; }

    public float Z { get; set; }

    public int Level { get; set; } = 1;

    public long Exp { get; set; }

    /// <summary>진행 (<see cref="CharacterProgress"/> 의 JSON). 자주 바뀌고 함께 읽고 쓰므로 자식 테이블 대신 열 하나에 둔다.</summary>
    public string Progress { get; set; } = "{}";

    /// <summary>낙관적 동시성 토큰 (저장마다 +1).</summary>
    public long Version { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// 캐릭터 진행 — 퀘스트 단계, 스킬 레벨, 장비 칸 → 아이템 코드, 귀속 · 소모 아이템 수량.
/// 게임이 쓰는 것만 채운다 (모르는 키는 그대로 저장 · 복원된다).
/// </summary>
public sealed class CharacterProgress
{
    /// <summary>퀘스트 ID → 단계 (완료 = 게임이 정한 값). M8 퀘스트 정의(<c>Neo:World:Quests</c>)가 있는 퀘스트는 끝낸 횟수.</summary>
    public Dictionary<string, int> Quests { get; set; } = new(StringComparer.Ordinal);

    /// <summary>진행 중인 퀘스트 ID → 목표별 진행 수 (M8, 처치 · 대화 — 모으기는 가방에서 센다).</summary>
    public Dictionary<string, List<int>> ActiveQuests { get; set; } = new(StringComparer.Ordinal);

    /// <summary>스킬 ID → 레벨.</summary>
    public Dictionary<string, int> Skills { get; set; } = new(StringComparer.Ordinal);

    /// <summary>장비 칸(예: "weapon") → 아이템 코드. 착용한 아이템이 거래 가능하면 원장 잔액을 함께 확인한다 (게임 규칙).</summary>
    public Dictionary<string, string> Equipped { get; set; } = new(StringComparer.Ordinal);

    /// <summary>귀속 · 소모 아이템 코드 → 수량 (거래 불가 — 원장 밖).</summary>
    public Dictionary<string, int> Bound { get; set; } = new(StringComparer.Ordinal);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static CharacterProgress FromJson(string? json)
        => string.IsNullOrWhiteSpace(json) ? new CharacterProgress() : JsonSerializer.Deserialize<CharacterProgress>(json, Json) ?? new CharacterProgress();

    public CharacterProgress Clone() => FromJson(ToJson());
}

/// <summary>저장소에서 읽은 캐릭터 (복사본).</summary>
public sealed record CharacterRecord
{
    public required Guid Id { get; init; }

    public required string UserId { get; init; }

    public required string Name { get; init; }

    public int MapId { get; init; }

    public float X { get; init; }

    public float Z { get; init; }

    public int Level { get; init; } = 1;

    public long Exp { get; init; }

    public string Progress { get; init; } = "{}";

    public long Version { get; init; }

    public DateTime CreatedAtUtc { get; init; }

    public DateTime UpdatedAtUtc { get; init; }

    /// <summary>월드 · 원장에서 쓰는 캐릭터 ID 문자열 (Guid 32자리).</summary>
    public string CharacterId => Id.ToString("N");

    public CharacterDto ToDto() => new(CharacterId, Name, MapId, Level, Exp, CreatedAtUtc);

    internal static CharacterRecord From(NeoWorldCharacter e) => new()
    {
        Id = e.Id,
        UserId = e.UserId,
        Name = e.Name,
        MapId = e.MapId,
        X = e.X,
        Z = e.Z,
        Level = e.Level,
        Exp = e.Exp,
        Progress = e.Progress,
        Version = e.Version,
        CreatedAtUtc = e.CreatedAtUtc,
        UpdatedAtUtc = e.UpdatedAtUtc,
    };
}

/// <summary>저장할 캐릭터 상태 (존 서버의 지연 저장). <see cref="ExpectedVersion"/> 이 DB 와 같을 때만 쓴다.</summary>
public sealed record CharacterSnapshot(Guid Id, long ExpectedVersion, int MapId, float X, float Z, int Level, long Exp, string Progress);

public enum CharacterSaveStatus
{
    Saved = 0,

    /// <summary>DB 의 버전이 다르다 — 다른 곳이 먼저 저장했다. 덮어쓰지 않는다.</summary>
    Conflict = 1,

    /// <summary>캐릭터가 없다 (지워졌다).</summary>
    NotFound = 2,
}

public readonly record struct CharacterSaveResult(CharacterSaveStatus Status, long Version);

/// <summary>캐릭터 API 응답.</summary>
public sealed record CharacterDto(string Id, string Name, int MapId, int Level, long Exp, DateTime CreatedAtUtc);

/// <summary>캐릭터 만들기 요청.</summary>
public sealed record CreateCharacterRequest(string Name);

/// <summary>캐릭터 · 월드 API 오류 코드.</summary>
public static class WorldCharacterErrors
{
    /// <summary>409 — 이미 있는 이름.</summary>
    public const string NameTaken = EntryErrorCodes.NameTaken;

    /// <summary>409 — 계정당 캐릭터 수 상한.</summary>
    public const string Limit = EntryErrorCodes.CharacterLimit;

    /// <summary>409 — 월드에 접속해 있는 캐릭터는 지울 수 없다.</summary>
    public const string Online = EntryErrorCodes.CharacterOnline;

    /// <summary>409 — 길드에 있는 캐릭터는 지울 수 없다 (먼저 떠난다 — 길드장은 넘기거나 해산, M9).</summary>
    public const string InGuild = EntryErrorCodes.CharacterInGuild;

    /// <summary>409 — 받지 않은 우편 첨부가 있는 캐릭터는 지울 수 없다 (M10).</summary>
    public const string HasMail = EntryErrorCodes.CharacterHasMail;

    /// <summary>409 — 열린 경매에 올렸거나 최고 입찰자인 캐릭터는 지울 수 없다 (M10).</summary>
    public const string InAuction = EntryErrorCodes.CharacterInAuction;

    /// <summary>404 — 없거나 이 계정의 캐릭터가 아니다.</summary>
    public const string NotFound = EntryErrorCodes.CharacterNotFound;
}

/// <summary>캐릭터 · 저장 설정 (<c>Neo:World:Persistence</c>).</summary>
public sealed partial class WorldPersistenceOptions
{
    /// <summary>계정당 캐릭터 수 상한. 기본 4.</summary>
    public int MaxCharactersPerAccount { get; set; } = 4;

    /// <summary>이름 길이 (글자 · 숫자 · '_'). 기본 2~16.</summary>
    public int NameMinLength { get; set; } = 2;

    public int NameMaxLength { get; set; } = 16;

    /// <summary>바뀐 캐릭터를 저장하는 간격 (§7: 30~60초). 기본 45초.</summary>
    public TimeSpan SaveInterval { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>저장 대기열 크기. 가득 차면 주기 저장은 다음 간격으로 미룬다 (퇴장 저장은 기다린다).</summary>
    public int SaveQueueCapacity { get; set; } = 1024;

    /// <summary>퇴장 · 존 이동 · kick 때 저장을 기다리는 최대 시간. 넘으면 저장은 뒤에서 계속하고 진행한다.</summary>
    public TimeSpan SaveTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>골드 드롭을 모아 원장에 한 번에 반영하는 간격 (§7). 기본 10초.</summary>
    public TimeSpan GoldFlushInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>골드 재화 코드. 기본 "gold".</summary>
    public string GoldCode { get; set; } = "gold";

    public void Validate()
    {
        if (MaxCharactersPerAccount < 1) throw new InvalidOperationException("Neo:World:Persistence:MaxCharactersPerAccount 는 1 이상이어야 합니다.");
        if (NameMinLength < 1 || NameMaxLength < NameMinLength || NameMaxLength > WorldCharacterModel.NameMaxLength)
            throw new InvalidOperationException($"Neo:World:Persistence 의 이름 길이는 1 ≤ 최소 ≤ 최대 ≤ {WorldCharacterModel.NameMaxLength} 이어야 합니다.");
        if (SaveInterval <= TimeSpan.Zero || GoldFlushInterval <= TimeSpan.Zero || SaveTimeout <= TimeSpan.Zero)
            throw new InvalidOperationException("Neo:World:Persistence 의 SaveInterval · GoldFlushInterval · SaveTimeout 은 0 보다 커야 합니다.");
        if (SaveQueueCapacity < 1) throw new InvalidOperationException("Neo:World:Persistence:SaveQueueCapacity 는 1 이상이어야 합니다.");
    }

    /// <summary>이름 규칙: 글자(한글 포함) · 숫자 · '_' 만, 길이 범위 안.</summary>
    public bool IsValidName(string? name)
        => name is not null && name.Length >= NameMinLength && name.Length <= NameMaxLength && NamePattern().IsMatch(name);

    [GeneratedRegex(@"^[\p{L}\p{N}_]+$")]
    private static partial Regex NamePattern();
}

/// <summary>캐릭터 테이블 모델.</summary>
public static class WorldCharacterModel
{
    public const int NameMaxLength = 32;
    public const int UserIdMaxLength = 128;

    /// <summary>캐릭터 테이블(<c>NeoWorldCharacters</c>)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoWorldCharacters(this ModelBuilder builder)
    {
        builder.Entity<NeoWorldCharacter>(b =>
        {
            b.ToTable("NeoWorldCharacters");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.UserId).IsRequired().HasMaxLength(UserIdMaxLength);
            b.Property(x => x.Name).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(x => x.Progress).IsRequired();
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasIndex(x => x.NormalizedName).IsUnique();
            b.HasIndex(x => x.UserId);
        });
        return builder;
    }

    internal static string Normalize(string name) => name.Trim().ToUpperInvariant();
}

/// <summary>캐릭터 API 경로.</summary>
public static class WorldCharacterRoutes
{
    public const string Characters = "api/world/characters";

    public static string Of(string characterId) => Characters + "/" + Uri.EscapeDataString(characterId);

    public static string WalletOf(string characterId) => Of(characterId) + "/wallet";
}
