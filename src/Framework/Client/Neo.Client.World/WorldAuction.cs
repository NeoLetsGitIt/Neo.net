using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>찾는 범위 (AuctionSearch.scope) — 서버 Neo.World.Auction.AuctionScopes 와 같다.</summary>
public static class WorldAuctionScopes
{
    public const byte All = 0;
    public const byte Mine = 1;
    public const byte Bids = 2;
}

/// <summary>정렬 (AuctionSearch.sort) — 서버 Neo.World.Auction.AuctionSorts 와 같다.</summary>
public static class WorldAuctionSorts
{
    public const byte EndingSoon = 0;
    public const byte PriceLow = 1;
    public const byte PriceHigh = 2;
    public const byte Newest = 3;
}

/// <summary>AuctionInfo.flags — 서버 Neo.World.Auction.AuctionFlags 와 같다.</summary>
public static class WorldAuctionFlags
{
    public const byte Mine = 1;
    public const byte HighestBidder = 2;
}

/// <summary>AuctionResult.action — 서버 Neo.World.Auction.AuctionActions 와 같다.</summary>
public static class WorldAuctionActions
{
    public const byte Search = 1;
    public const byte Create = 2;
    public const byte Bid = 3;
    public const byte Buyout = 4;
    public const byte Cancel = 5;
}

/// <summary>AuctionResult.code — 서버 Neo.World.Auction.AuctionResultCodes 와 같다.</summary>
public static class WorldAuctionResultCodes
{
    public const byte Ok = 0;

    /// <summary>이 서버는 경매장을 쓰지 않는다.</summary>
    public const byte Unavailable = 1;

    /// <summary>없는(끝난 · 팔린 · 거둔) 경매 · 모르는 아이템.</summary>
    public const byte NotFound = 2;

    /// <summary>경매인과 멀다.</summary>
    public const byte TooFar = 3;

    /// <summary>개수 0 · 시작가 0 · 즉시 구매가가 시작가보다 낮음 · 상한 초과 · 모르는 기간 · 모르는 찾기 조건.</summary>
    public const byte InvalidAmount = 4;

    /// <summary>그만큼 갖고 있지 않다 (올리기).</summary>
    public const byte NotOwned = 5;

    /// <summary>거래할 수 없는 아이템.</summary>
    public const byte NotTradable = 6;

    /// <summary>골드가 모자란다 (올리는 값 · 입찰 · 구매).</summary>
    public const byte NotEnoughGold = 7;

    /// <summary>올려 둘 수 있는 수를 넘었다.</summary>
    public const byte TooManyListings = 8;

    /// <summary>입찰가가 낮다 (<c>price</c> 가 최소 금액).</summary>
    public const byte BidTooLow = 9;

    /// <summary>자기(같은 계정)가 올린 경매에는 입찰할 수 없다.</summary>
    public const byte Self = 10;

    /// <summary>즉시 구매가가 없다.</summary>
    public const byte NoBuyout = 11;

    /// <summary>입찰이 있어 거둘 수 없다.</summary>
    public const byte HasBids = 12;

    /// <summary>내가 올린 경매가 아니다.</summary>
    public const byte NotSeller = 13;

    /// <summary>앞 요청이 많이 밀렸다 · 원장이 바쁘다 — 다시.</summary>
    public const byte Busy = 14;

    /// <summary>가방(원장)을 아직 읽는 중.</summary>
    public const byte Loading = 15;

    /// <summary>거래 중에는 올리기 · 입찰 · 구매를 할 수 없다.</summary>
    public const byte InTrade = 16;
}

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
