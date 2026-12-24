using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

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

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<TradeRequested>(Handle);
        connection.Route<TradeState>(Handle);
        connection.Route<TradeResult>(Handle);
        connection.Route<TradeClosed>(Handle);
    }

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

/// <summary>거래 요청 — <c>connection.RespondTrade(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Trade"/> 의 이벤트로 온다.</summary>
public static class WorldTradeRequests
{
    /// <summary>캐릭터 이름으로 거래를 신청한다 (같은 존 · 가까이). 결과는 <see cref="WorldTrade.Result"/> (Request), 상대가 받으면 <see cref="WorldTrade.Changed"/>.</summary>
    public static bool RequestTrade(this WorldConnection connection, string characterName) => connection.Send(new TradeRequest { Target = characterName });

    /// <summary>받은 신청(<see cref="WorldTrade.Requests"/> 의 <c>TradeId</c>)에 답한다. 수락하면 창이 열린다.</summary>
    public static bool RespondTrade(this WorldConnection connection, string tradeId, bool accept)
    {
        connection.Trade.Forget(tradeId);
        return connection.Send(new TradeRespond { TradeId = tradeId, Accept = accept });
    }

    /// <summary>내 제안 전체를 바꾼다 (골드 · 아이템 ID → 수). 상대의 잠금 · 양쪽 확정이 풀린다. 잠근 뒤에는 Locked.</summary>
    public static bool OfferTrade(this WorldConnection connection, uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var offer = new TradeOffer { Gold = gold };
        WorldStacks.Add(offer.Items, items);
        return connection.Send(offer);
    }

    /// <summary>내 제안을 잠근다 — 둘 다 잠그면 확정할 수 있다.</summary>
    public static bool LockTrade(this WorldConnection connection) => connection.Send(new TradeLock());

    /// <summary>확정한다 — 둘 다 확정하면 서버가 원장 작업 하나로 주고받는다 (<see cref="WorldTrade.Closed"/> Completed).</summary>
    public static bool ConfirmTrade(this WorldConnection connection) => connection.Send(new TradeConfirm());

    /// <summary>신청 · 창을 닫는다 (주고받는 중이면 Settling).</summary>
    public static bool CancelTrade(this WorldConnection connection) => connection.Send(new TradeCancel());
}
