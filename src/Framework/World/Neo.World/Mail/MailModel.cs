using Neo.World.Characters;
using Neo.World.Storage;

namespace Neo.World.Mail;

/// <summary>
/// 우편 (M10, <c>Neo:World:Mail</c>). 첨부는 보내는 순간 원장의 우편 보관(소유자 <see cref="Owner"/>)으로 옮겨지고, 받을 때 캐릭터로 옮겨진다.
/// 저장소(<c>AddNeoWorldMail&lt;TContext&gt;()</c>)를 붙인 존 서버에서만 쓴다.
/// </summary>
public sealed class WorldMailOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>우편함 (맵 위의 자리 — 창고 NPC 와 같다). 비면 어디서나 쓴다.</summary>
    public List<StorageNpcDefinition> Npcs { get; set; } = [];

    /// <summary>우편함과 이 거리(m) 안에서만 쓴다 (<see cref="Npcs"/> 가 있을 때).</summary>
    public float Range { get; set; } = 5;

    /// <summary>플레이어 우편 한 통의 값 (골드, 없앤다). 0 이면 공짜.</summary>
    public int Postage { get; set; } = 1;

    /// <summary>한 통에 붙일 수 있는 아이템 종류 수.</summary>
    public int MaxItems { get; set; } = 5;

    public int SubjectMaxLength { get; set; } = 40;

    public int BodyMaxLength { get; set; } = 500;

    /// <summary>받은 우편이 이만큼이면 플레이어 우편은 거절한다 (경매 · 시스템 · 반송은 언제나 받는다).</summary>
    public int MailboxSize { get; set; } = 100;

    /// <summary>목록으로 보내는 우편 수 (새것부터).</summary>
    public int ListSize { get; set; } = 50;

    /// <summary>한 캐릭터가 1분에 보낼 수 있는 우편 수.</summary>
    public int SendsPerMinute { get; set; } = 10;

    /// <summary>
    /// 우편의 수명. 지나면 첨부가 없거나 받은 우편은 지우고, 받지 않은 첨부가 있는 플레이어 우편은 보낸 사람에게 돌려보낸다.
    /// 경매 · 시스템 · 반송 우편은 첨부를 받을 때까지 사라지지 않는다 (자산을 없애지 않는다).
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(30);

    /// <summary>만료를 확인하는 간격.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>원장 응답을 못 받았을 때 같은 참조 ID 로 다시 보내는 횟수.</summary>
    public int LedgerAttempts { get; set; } = 3;

    /// <summary>원장의 우편 보관 소유자 ID (받는 캐릭터마다 하나 — 받지 않은 첨부의 합과 같다).</summary>
    public static string Owner(string characterId) => "mail:" + characterId;

    internal void Validate()
    {
        if (Range <= 0 || Postage < 0 || MaxItems is < 0 or > 10 || SubjectMaxLength is < 1 or > MailStoreModel.SubjectMaxLength
            || BodyMaxLength is < 0 or > MailStoreModel.BodyMaxLength || MailboxSize < 1 || ListSize is < 1 or > 100 || SendsPerMinute < 1
            || Lifetime <= TimeSpan.Zero || SweepInterval <= TimeSpan.Zero || LedgerAttempts < 1)
        {
            throw new InvalidOperationException(
                $"Neo:World:Mail 을 확인하세요: Range > 0, Postage ≥ 0, MaxItems 0~10, SubjectMaxLength 1~{MailStoreModel.SubjectMaxLength}, BodyMaxLength 0~{MailStoreModel.BodyMaxLength}, MailboxSize · SendsPerMinute · LedgerAttempts ≥ 1, ListSize 1~100, Lifetime · SweepInterval > 0.");
        }

        StorageNpcDefinition.Validate(Npcs, "Neo:World:Mail:Npcs");
    }
}

/// <summary>우편 종류 (<c>MailInfo.kind</c>).</summary>
public static class MailKinds
{
    public const byte Player = 1;
    public const byte System = 2;

    /// <summary>경매: 낙찰 · 즉시 구매한 물건.</summary>
    public const byte AuctionWon = 3;

    /// <summary>경매: 판매 대금 (수수료를 뺀).</summary>
    public const byte AuctionSold = 4;

    /// <summary>경매: 더 높은 입찰에 밀려 돌아온 골드.</summary>
    public const byte AuctionOutbid = 5;

    /// <summary>경매: 입찰 없이 끝나 돌아온 물건.</summary>
    public const byte AuctionExpired = 6;

    /// <summary>경매: 거둬들인 물건.</summary>
    public const byte AuctionCancelled = 7;

    /// <summary>받지 않아 보낸 사람에게 돌아온 우편.</summary>
    public const byte Returned = 8;
}

/// <summary>우편 한 통.</summary>
public sealed record WorldMail
{
    public required string MailId { get; init; }

    public byte Kind { get; init; }

    public string FromName { get; init; } = "";

    public string Subject { get; init; } = "";

    public string Body { get; init; } = "";

    public WorldAssets Assets { get; init; } = WorldAssets.None;

    /// <summary>아직 받지 않은 첨부가 있다.</summary>
    public bool Claimable { get; init; }

    public bool Read { get; init; }

    public DateTime CreatedAtUtc { get; init; }

    public DateTime? ExpiresAtUtc { get; init; }

    /// <summary>경매 우편: 그 경매의 아이템 (원장 코드) · 개수.</summary>
    public string AboutCode { get; init; } = "";

    public long AboutCount { get; init; }
}

/// <summary>받은 우편 (새것부터 일부) · 전체 수 · 읽지 않은 수.</summary>
public sealed record WorldMailbox(IReadOnlyList<WorldMail> Mails, int Total, int Unread);

/// <summary>플레이어가 보내는 우편.</summary>
public sealed record WorldMailDraft(string SenderId, string SenderName, string RecipientId, string RecipientName, string Subject, string Body, WorldAssets Assets);

/// <summary><c>MailResult.action</c>.</summary>
public static class MailActions
{
    public const byte Send = 1;
    public const byte List = 2;
    public const byte Open = 3;
    public const byte Claim = 4;
    public const byte Delete = 5;
}

/// <summary><c>MailResult.code</c>.</summary>
public static class MailResultCodes
{
    public const byte Ok = 0;

    /// <summary>이 서버는 우편을 쓰지 않는다 (저장 · 원장 · 우편 저장소 없음).</summary>
    public const byte Unavailable = 1;

    /// <summary>모르는 우편 · 모르는 아이템.</summary>
    public const byte NotFound = 2;

    /// <summary>우편함과 멀다.</summary>
    public const byte TooFar = 3;

    /// <summary>제목이 비었거나 제목 · 본문이 너무 길다.</summary>
    public const byte InvalidText = 4;

    /// <summary>0개 · 같은 아이템 두 번 · 너무 많은 종류.</summary>
    public const byte InvalidAmount = 5;

    /// <summary>골드(우편값 포함) · 아이템이 모자란다.</summary>
    public const byte NotOwned = 6;

    /// <summary>우편으로 보낼 수 없는 아이템 (거래 불가 · 귀속 — 계정 귀속은 같은 계정의 캐릭터에게만).</summary>
    public const byte NotSendable = 7;

    /// <summary>받는 사람의 우편함이 가득 찼다.</summary>
    public const byte MailboxFull = 8;

    /// <summary>가방 칸이 모자란다.</summary>
    public const byte BagFull = 9;

    /// <summary>앞 요청이 많이 밀렸다 · 원장이 바쁘다 — 다시.</summary>
    public const byte Busy = 10;

    /// <summary>가방(원장)을 아직 읽는 중.</summary>
    public const byte Loading = 11;

    /// <summary>거래 중에는 첨부를 보낼 수 없다.</summary>
    public const byte InTrade = 12;

    /// <summary>자기에게는 보낼 수 없다.</summary>
    public const byte Self = 13;

    /// <summary>받을 첨부가 없다 (이미 받았다).</summary>
    public const byte NothingToClaim = 14;

    /// <summary>받지 않은 첨부가 있어 지울 수 없다.</summary>
    public const byte HasAttachments = 15;

    /// <summary>채팅 필터가 막았다.</summary>
    public const byte Blocked = 16;

    /// <summary>1분에 보낼 수 있는 수를 넘었다.</summary>
    public const byte RateLimited = 17;

    /// <summary>그 이름의 캐릭터가 없다.</summary>
    public const byte RecipientNotFound = 18;
}
