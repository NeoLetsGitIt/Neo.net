using Neo.World.Protocol;

namespace Neo.World.Trade;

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
