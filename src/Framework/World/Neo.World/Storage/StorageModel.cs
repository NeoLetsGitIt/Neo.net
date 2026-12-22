namespace Neo.World.Storage;

/// <summary>
/// 계정 창고 (M9, <c>Neo:World:Storage</c>): 한 계정의 캐릭터 모두가 함께 쓰는 칸. 내용은 원장에 — 소유자 <see cref="Owner"/>.
/// 창고 NPC 근처에서 열고, 넣기 · 꺼내기는 캐릭터 ↔ 계정 원장 작업 하나.
/// </summary>
public sealed class WorldStorageOptions
{
    /// <summary>창고 NPC (맵 위의 자리 — 퀘스트 NPC 와 같다). 비면 창고를 쓰지 않는다.</summary>
    public List<StorageNpcDefinition> Npcs { get; set; } = [];

    /// <summary>창고 칸 (아이템 종류 수, 0 = 제한 없음). 골드는 칸을 차지하지 않는다.</summary>
    public int Slots { get; set; } = 50;

    /// <summary>NPC 와 이 거리(m) 안에서만 열고 넣고 꺼낸다.</summary>
    public float Range { get; set; } = 5;

    /// <summary>한 번에 넣거나 꺼내는 아이템 종류 수.</summary>
    public int MaxItemsPerRequest { get; set; } = 10;

    /// <summary>원장 작업을 응답을 못 받았을 때 같은 참조 ID 로 다시 보내는 횟수.</summary>
    public int LedgerAttempts { get; set; } = 3;

    public bool Enabled => Npcs.Count > 0;

    public StorageNpcDefinition? FindNpc(ushort id) => Npcs.Find(n => n.Id == id);

    /// <summary>원장의 계정 창고 소유자 ID (계정 ID 는 120자 이하 — 원장 소유자 ID 는 128자까지).</summary>
    public static string Owner(string userId) => "account:" + userId;

    internal void Validate()
    {
        if (Slots is < 0 or > 1000 || Range <= 0 || MaxItemsPerRequest is < 1 or > 100 || LedgerAttempts < 1)
        {
            throw new InvalidOperationException("Neo:World:Storage 를 확인하세요: Slots 0~1000, Range > 0, MaxItemsPerRequest 1~100, LedgerAttempts ≥ 1.");
        }

        StorageNpcDefinition.Validate(Npcs, "Neo:World:Storage:Npcs");
    }
}

/// <summary>창고 NPC · 우편함 · 경매인 — 맵 위의 자리 (<c>StorageCatalog</c> · <c>MailCatalog</c> · <c>AuctionCatalog</c> 의 <c>QuestNpcInfo</c> 로 보낸다).</summary>
public sealed class StorageNpcDefinition
{
    public ushort Id { get; set; }

    public string Name { get; set; } = "";

    public ushort MapId { get; set; }

    public float X { get; set; }

    public float Z { get; set; }

    internal static void Validate(List<StorageNpcDefinition> npcs, string section)
    {
        var ids = new HashSet<ushort>();
        foreach (var npc in npcs)
        {
            if (npc.Id == 0 || !ids.Add(npc.Id) || npc.MapId == 0)
            {
                throw new InvalidOperationException($"{section} — NPC ID {npc.Id} 가 0 이거나 겹치거나 맵이 없습니다.");
            }
        }
    }
}

/// <summary><c>StorageResult.action</c>.</summary>
public static class StorageActions
{
    public const byte Open = 1;
    public const byte Deposit = 2;
    public const byte Withdraw = 3;
}

/// <summary><c>StorageResult.code</c>.</summary>
public static class StorageResultCodes
{
    public const byte Ok = 0;

    /// <summary>이 서버는 창고를 쓰지 않는다 (저장 · 원장 · 창고 NPC 없음).</summary>
    public const byte Unavailable = 1;

    /// <summary>모르는 NPC · 모르는 아이템.</summary>
    public const byte NotFound = 2;

    /// <summary>NPC 와 멀다 (다른 맵 포함).</summary>
    public const byte TooFar = 3;

    /// <summary>창고를 열지 않았다.</summary>
    public const byte NotOpen = 4;

    /// <summary>아무것도 없음 · 0개 · 같은 아이템 두 번 · 너무 많은 종류.</summary>
    public const byte InvalidAmount = 5;

    /// <summary>그만큼 갖고 있지 않다 (넣기: 가방, 꺼내기: 창고).</summary>
    public const byte NotOwned = 6;

    /// <summary>캐릭터 귀속 아이템은 창고에 넣을 수 없다.</summary>
    public const byte CharacterBound = 7;

    /// <summary>창고 칸이 모자란다.</summary>
    public const byte StorageFull = 8;

    /// <summary>가방 칸이 모자란다.</summary>
    public const byte BagFull = 9;

    /// <summary>같은 계정의 다른 창고 요청이 처리 중 · 원장이 바쁘다 — 다시.</summary>
    public const byte Busy = 10;

    /// <summary>가방(원장)을 아직 읽는 중.</summary>
    public const byte Loading = 11;

    /// <summary>거래 중에는 창고를 쓸 수 없다 (거래 창에 올린 것이 사라지지 않게).</summary>
    public const byte InTrade = 12;
}
