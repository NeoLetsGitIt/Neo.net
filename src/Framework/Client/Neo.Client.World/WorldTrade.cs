using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary><c>TradeResult.action</c> — 서버 Neo.World.Trade.TradeActions 와 같다.</summary>
public static class WorldTradeActions
{
    public const byte Request = 1;
    public const byte Respond = 2;
    public const byte Offer = 3;
    public const byte Lock = 4;
    public const byte Confirm = 5;
    public const byte Cancel = 6;
}

/// <summary><c>TradeResult.code</c> — 서버 Neo.World.Trade.TradeResultCodes 와 같다.</summary>
public static class WorldTradeResultCodes
{
    public const byte Ok = 0;
    public const byte NotFound = 1;
    public const byte Self = 2;

    /// <summary>상대가 다른 거래 중이다.</summary>
    public const byte PartnerBusy = 3;

    public const byte TooFar = 4;

    /// <summary>열린 거래가 없다 (또는 다른 거래 ID).</summary>
    public const byte NoTrade = 5;

    /// <summary>잠근 뒤에는 제안을 바꿀 수 없다.</summary>
    public const byte Locked = 6;

    /// <summary>둘 다 잠가야 확정할 수 있다.</summary>
    public const byte NotLocked = 7;

    public const byte NotOwned = 8;
    public const byte UnknownItem = 9;
    public const byte NotTradable = 10;
    public const byte InvalidOffer = 11;

    /// <summary>가방을 읽는 중 (입장 직후).</summary>
    public const byte Loading = 12;

    public const byte AlreadyTrading = 13;

    /// <summary>이 서버는 거래를 하지 않는다 (저장 · 원장이 꺼져 있다).</summary>
    public const byte Unavailable = 14;

    /// <summary>주고받는 중 — 취소할 수 없다.</summary>
    public const byte Settling = 15;

    public const byte BagFull = 16;
}

/// <summary><c>TradeClosed.reason</c> — 서버 Neo.World.Trade.TradeCloseReasons 와 같다.</summary>
public static class WorldTradeCloseReasons
{
    public const byte Completed = 1;
    public const byte Cancelled = 2;
    public const byte Declined = 3;

    /// <summary>신청에 답이 없었거나 창이 너무 오래 열려 있었다.</summary>
    public const byte Expired = 4;

    public const byte TooFar = 5;

    /// <summary>한쪽이 떠났다 (끊김 · 존 이동 · 퇴장).</summary>
    public const byte Left = 6;

    /// <summary>원장 반영 실패 — 아무것도 바뀌지 않았다.</summary>
    public const byte Failed = 7;

    public const byte BagFull = 8;

    /// <summary>잠근 뒤 다른 곳에서 써 버렸다 — 아무것도 바뀌지 않았다.</summary>
    public const byte NotOwned = 9;
}

/// <summary>
/// 내 거래 (<see cref="WorldConnection.Trade"/>, 메인 스레드에서 채운다): 받은 신청, 열린 창(내 쪽 · 상대 쪽 제안 · 잠금 · 확정).
/// 서버가 거래 하나를 상태 하나(<c>TradeState</c>, 버전이 오른다)로 보내므로 그대로 그리면 된다. 끊기거나 존을 옮기면 서버가 거래를 닫는다 — 다시 들어오면 비운다.
/// </summary>
public sealed class WorldTrade
{
    private readonly List<TradeRequested> _requests = new();
    private TradeState? _state;

    /// <summary>받은 거래 신청 (답하면 · 닫히면 빠진다).</summary>
    public IReadOnlyList<TradeRequested> Requests => _requests;

    /// <summary>열린 거래 창 (없으면 null) — 내 쪽 <c>My*</c> · 상대 쪽 <c>Their*</c>.</summary>
    public TradeState? Current => _state;

    public bool IsOpen => _state is not null;

    /// <summary>열린 거래 ID (없으면 빈 문자열).</summary>
    public string TradeId => _state?.TradeId ?? "";

    /// <summary>둘 다 잠갔다 — 확정할 수 있다.</summary>
    public bool CanConfirm => _state is { MyLocked: true, TheirLocked: true, MyConfirmed: false };

    /// <summary>거래 신청을 받았다.</summary>
    public event Action<TradeRequested>? Requested;

    /// <summary>창이 열렸거나 바뀌었다 (<see cref="Current"/>).</summary>
    public event Action? Changed;

    /// <summary>요청 결과 (<see cref="WorldTradeActions"/> · <see cref="WorldTradeResultCodes"/>).</summary>
    public event Action<TradeResult>? Result;

    /// <summary>거래가 끝났다 (<see cref="WorldTradeCloseReasons"/> — Completed 면 가방이 곧 바뀐다).</summary>
    public event Action<TradeClosed>? Closed;

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case TradeRequested requested:
                _requests.RemoveAll(r => r.TradeId == requested.TradeId);
                _requests.Add(requested);
                Requested?.Invoke(requested);
                break;
            case TradeState state:
                if (_state is null || _state.TradeId != state.TradeId || state.Version >= _state.Version)
                {
                    _state = state;
                    _requests.RemoveAll(r => r.TradeId == state.TradeId);
                    Changed?.Invoke();
                }

                break;
            case TradeResult result:
                Result?.Invoke(result);
                break;
            case TradeClosed closed:
                _requests.RemoveAll(r => r.TradeId == closed.TradeId);
                if (_state?.TradeId == closed.TradeId)
                {
                    _state = null;
                    Changed?.Invoke();
                }

                Closed?.Invoke(closed);
                break;
        }
    }

    internal void Forget(string tradeId) => _requests.RemoveAll(r => r.TradeId == tradeId);

    /// <summary>새 세션 (재접속 · 다른 서버) — 서버는 끊길 때 거래를 닫았다.</summary>
    internal void Reset()
    {
        _requests.Clear();
        if (_state is not null)
        {
            _state = null;
            Changed?.Invoke();
        }
    }
}
