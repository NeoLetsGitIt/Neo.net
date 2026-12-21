namespace Neo.World.Trade;

/// <summary><c>TradeResult.action</c>.</summary>
public static class TradeActions
{
    public const byte Request = 1;
    public const byte Respond = 2;
    public const byte Offer = 3;
    public const byte Lock = 4;
    public const byte Confirm = 5;
    public const byte Cancel = 6;
}

/// <summary><c>TradeResult.code</c>.</summary>
public static class TradeResultCodes
{
    public const byte Ok = 0;

    /// <summary>그 이름의 캐릭터가 이 존 서버에 없다 (접속 안 함 · 재접속 유예 중).</summary>
    public const byte NotFound = 1;

    /// <summary>자기 자신.</summary>
    public const byte Self = 2;

    /// <summary>상대가 다른 거래 중이다 (신청을 받은 것 포함).</summary>
    public const byte PartnerBusy = 3;

    /// <summary>같은 존이 아니거나 <see cref="WorldTradeOptions.Range"/> 밖.</summary>
    public const byte TooFar = 4;

    /// <summary>거래가 없다 · 끝났다 · 다른 거래 ID.</summary>
    public const byte NoTrade = 5;

    /// <summary>잠근 뒤에는 제안을 바꿀 수 없다.</summary>
    public const byte Locked = 6;

    /// <summary>둘 다 잠가야 확정할 수 있다.</summary>
    public const byte NotLocked = 7;

    /// <summary>그만큼 갖고 있지 않다 (아이템 · 골드).</summary>
    public const byte NotOwned = 8;

    /// <summary>모르는 아이템.</summary>
    public const byte UnknownItem = 9;

    /// <summary>거래할 수 없는 아이템 (<c>ItemDefinition.Tradable = false</c>).</summary>
    public const byte NotTradable = 10;

    /// <summary>한 번에 내놓을 수 있는 종류 수(<see cref="WorldTradeOptions.MaxItems"/>)를 넘었다 · 같은 아이템을 두 번 · 개수 0.</summary>
    public const byte InvalidOffer = 11;

    /// <summary>가방 · 캐릭터를 아직 읽는 중 (입장 직후) — 잠시 뒤 다시.</summary>
    public const byte Loading = 12;

    /// <summary>이미 거래 중이다 (먼저 닫는다).</summary>
    public const byte AlreadyTrading = 13;

    /// <summary>이 존 서버에서는 거래를 하지 않는다 (저장 · 원장을 끈 서버, <see cref="WorldTradeOptions.Enabled"/> = false).</summary>
    public const byte Unavailable = 14;

    /// <summary>주고받는 중이라 취소할 수 없다 — 곧 TradeClosed 가 온다.</summary>
    public const byte Settling = 15;

    /// <summary>받는 쪽 가방에 자리가 없다 (<c>Neo:World:Combat:BagSlots</c>).</summary>
    public const byte BagFull = 16;
}

/// <summary><c>TradeClosed.reason</c>.</summary>
public static class TradeCloseReasons
{
    /// <summary>주고받았다 (원장 작업 하나로).</summary>
    public const byte Completed = 1;

    public const byte Cancelled = 2;

    public const byte Declined = 3;

    /// <summary>신청에 답이 없거나(<see cref="WorldTradeOptions.RequestLifetime"/>) 창을 너무 오래 열어 두었다(<see cref="WorldTradeOptions.Timeout"/>).</summary>
    public const byte Expired = 4;

    /// <summary>둘이 멀어졌다 (<see cref="WorldTradeOptions.KeepRange"/>).</summary>
    public const byte TooFar = 5;

    /// <summary>한쪽이 떠났다 (끊김 · 존 이동 · 로그아웃 · kick).</summary>
    public const byte Left = 6;

    /// <summary>원장이 받지 않았다 (잔액 부족이 아닌 오류 · 응답 없음).</summary>
    public const byte Failed = 7;

    public const byte BagFull = 8;

    /// <summary>주고받기 직전 확인에서 내놓은 것을 더 갖고 있지 않았다 (원장 잔액 부족 포함).</summary>
    public const byte NotOwned = 9;
}

/// <summary>
/// 플레이어 간 거래 설정 (<c>Neo:World:Trade</c>). 거래는 같은 존(같은 존 서버)의 두 캐릭터 사이에서만 —
/// 신청 · 수락 · 확정 때 <see cref="Range"/> 안이어야 하고, 창이 열린 동안 <see cref="KeepRange"/> 밖으로 멀어지면 닫힌다.
/// </summary>
public sealed class WorldTradeOptions
{
    /// <summary>거래를 받는다 (저장 · 원장 — <c>AddPersistence</c> — 이 있어야 한다).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>신청 · 수락 · 확정할 수 있는 거리 (m).</summary>
    public float Range { get; set; } = 8;

    /// <summary>창이 열린 동안 이보다 멀어지면 닫는다 (m, <see cref="Range"/> 이상).</summary>
    public float KeepRange { get; set; } = 12;

    /// <summary>신청에 답을 기다리는 시간.</summary>
    public TimeSpan RequestLifetime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>창이 열려 있을 수 있는 시간 (수락부터).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>거리 · 시간을 확인하는 간격.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>한쪽이 한 번에 내놓을 수 있는 아이템 종류 수.</summary>
    public int MaxItems { get; set; } = 8;

    /// <summary>원장 작업을 보내는 횟수 (응답을 못 받으면 같은 거래 ID 로 다시 — 원장이 한 번만 반영한다).</summary>
    public int SettleAttempts { get; set; } = 3;

    internal void Validate()
    {
        if (Range <= 0 || KeepRange < Range || RequestLifetime <= TimeSpan.Zero || Timeout <= TimeSpan.Zero || CheckInterval <= TimeSpan.Zero
            || MaxItems is < 1 or > 64 || SettleAttempts is < 1 or > 10)
        {
            throw new InvalidOperationException("Neo:World:Trade 를 확인하세요: Range > 0, KeepRange ≥ Range, RequestLifetime · Timeout · CheckInterval > 0, MaxItems 1~64, SettleAttempts 1~10.");
        }
    }
}

/// <summary>끝난 거래 하나 (<see cref="Entry.WorldEntryHost.TradeCompleted"/> · <c>TradeClosed</c>).</summary>
/// <param name="TradeId">원장 참조 ID.</param>
/// <param name="A">신청한 쪽 캐릭터 ID.</param>
/// <param name="B">받은 쪽 캐릭터 ID.</param>
/// <param name="Reason"><see cref="TradeCloseReasons"/>.</param>
/// <param name="SettleMilliseconds">둘 다 확정한 뒤 원장 반영까지 (완료 · 실패만, 아니면 0).</param>
public sealed record WorldTradeOutcome(string TradeId, string A, string B, byte Reason, double SettleMilliseconds);
