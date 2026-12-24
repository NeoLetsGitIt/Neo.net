using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// 경매장 (<see cref="WorldConnection.Auction"/>, 메인 스레드에서 채운다): 경매인 자리 · 기간 · 수수료, 마지막으로 찾은 쪽.
/// 물건 · 대금 · 환불은 모두 우편으로 온다 (<see cref="WorldMailbox.Arrived"/>). 가격은 다른 사람의 입찰로 바뀔 수 있다 — 다시 찾으면 새 값이다.
/// </summary>
public sealed class WorldAuction
{
    private readonly List<QuestNpcInfo> _npcs = new();
    private readonly List<TimeSpan> _durations = new();
    private readonly List<AuctionInfo> _auctions = new();

    /// <summary>이 서버가 경매장을 쓴다 (입장 때 안내가 왔다).</summary>
    public bool Available { get; private set; }

    /// <summary>경매인 (모든 맵). 비면 어디서나 쓴다.</summary>
    public IReadOnlyList<QuestNpcInfo> Npcs => _npcs;

    /// <summary>고를 수 있는 기간 — <see cref="WorldConnection.CreateAuction"/> 의 순번.</summary>
    public IReadOnlyList<TimeSpan> Durations => _durations;

    /// <summary>올리는 값 (골드, 돌려받지 않는다).</summary>
    public uint ListingFee { get; private set; }

    /// <summary>팔렸을 때 떼는 수수료 (%).</summary>
    public int SaleFeePercent { get; private set; }

    /// <summary>한 캐릭터가 동시에 올릴 수 있는 수.</summary>
    public int MaxListings { get; private set; }

    /// <summary>마지막으로 찾은 범위 (<see cref="WorldAuctionScopes"/>) · 쪽 · 다음 쪽이 있는지.</summary>
    public byte Scope { get; private set; }

    public int Page { get; private set; }

    public bool More { get; private set; }

    public IReadOnlyList<AuctionInfo> Auctions => _auctions;

    /// <summary>팔렸을 때 받을 골드 (수수료를 뺀).</summary>
    public uint Proceeds(uint price) => price - (uint)((ulong)price * (ulong)SaleFeePercent / 100);

    /// <summary>입장 때 경매장 안내가 왔다.</summary>
    public event Action? CatalogChanged;

    /// <summary>찾은 쪽이 왔다.</summary>
    public event Action? Changed;

    /// <summary>요청 결과 (<see cref="WorldAuctionActions"/> · <see cref="WorldAuctionResultCodes"/>).</summary>
    public event Action<AuctionResult>? Result;

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<AuctionCatalog>(Handle);
        connection.Route<AuctionPage>(Handle);
        connection.Route<AuctionResult>(Handle);
    }

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case AuctionCatalog catalog:
                Available = true;
                _npcs.Clear();
                _npcs.AddRange(catalog.Npcs);
                _durations.Clear();
                foreach (var seconds in catalog.Durations)
                {
                    _durations.Add(TimeSpan.FromSeconds(seconds));
                }

                ListingFee = catalog.ListingFee;
                SaleFeePercent = catalog.SaleFeePercent;
                MaxListings = catalog.MaxListings;
                CatalogChanged?.Invoke();
                break;
            case AuctionPage page:
                Scope = page.Scope;
                Page = page.Page;
                More = page.More;
                _auctions.Clear();
                _auctions.AddRange(page.Auctions);
                Changed?.Invoke();
                break;
            case AuctionResult result:
                Result?.Invoke(result);
                break;
        }
    }
}

/// <summary>경매장 요청 — <c>connection.CreateAuction(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Auction"/> 의 이벤트로 온다.</summary>
public static class WorldAuctionRequests
{
    /// <summary>경매를 찾는다 (아이템 하나 또는 이름의 일부, 비우면 모두) → <see cref="WorldAuction.Changed"/>.</summary>
    public static bool SearchAuctions(this WorldConnection connection, byte scope = WorldAuctionScopes.All, string text = "", ushort itemId = 0, byte sort = WorldAuctionSorts.EndingSoon, ushort page = 0)
        => connection.Send(new AuctionSearch { Scope = scope, Text = text, ItemId = itemId, Sort = sort, Page = page });

    /// <summary>
    /// 가방의 아이템을 경매에 올린다 (<paramref name="buyout"/> 0 = 즉시 구매 없음, <paramref name="duration"/> 은 <see cref="WorldAuction.Durations"/> 의 순번).
    /// 결과는 <see cref="WorldAuction.Result"/> (Create). 팔리면 대금이, 안 팔리면 물건이 우편으로 온다.
    /// </summary>
    public static bool CreateAuction(this WorldConnection connection, ushort itemId, uint count, uint startPrice, uint buyout = 0, byte duration = 0)
        => connection.Send(new AuctionCreate { ItemId = itemId, Count = count, StartPrice = startPrice, Buyout = buyout, Duration = duration });

    /// <summary>입찰한다 — 골드가 바로 맡겨지고, 밀려나면 우편으로 돌아온다. 낮으면 BidTooLow 와 최소 금액이 온다.</summary>
    public static bool BidAuction(this WorldConnection connection, string auctionId, uint amount) => connection.Send(new AuctionBid { AuctionId = auctionId, Amount = amount });

    /// <summary>즉시 구매한다 — 물건은 우편으로 온다.</summary>
    public static bool BuyoutAuction(this WorldConnection connection, string auctionId) => connection.Send(new AuctionBuyout { AuctionId = auctionId });

    /// <summary>내가 올린 경매를 거둔다 (입찰이 없을 때만) — 물건은 우편으로 온다.</summary>
    public static bool CancelAuction(this WorldConnection connection, string auctionId) => connection.Send(new AuctionCancel { AuctionId = auctionId });
}
