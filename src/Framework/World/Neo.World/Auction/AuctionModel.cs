using Neo.World.Storage;

namespace Neo.World.Auction;

/// <summary>
/// 경매장 (M10, <c>Neo:World:Auction</c>). 올린 물건과 입찰 골드는 원장의 경매 보관(소유자 <see cref="Owner"/>)에 맡겨지고,
/// 끝나면 물건 · 대금 · 환불이 우편으로 간다. 저장소(<c>AddNeoWorldAuctions&lt;TContext&gt;()</c>)를 붙인 존 서버에서만 쓴다.
/// </summary>
public sealed class WorldAuctionOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>경매인 (맵 위의 자리). 비면 어디서나 쓴다.</summary>
    public List<StorageNpcDefinition> Npcs { get; set; } = [];

    /// <summary>경매인과 이 거리(m) 안에서만 쓴다 (<see cref="Npcs"/> 가 있을 때).</summary>
    public float Range { get; set; } = 5;

    /// <summary>고를 수 있는 기간. 비면 2 · 12 · 24 시간.</summary>
    public List<TimeSpan> Durations { get; set; } = [];

    /// <summary>올리는 값 (골드, 돌려받지 않는다).</summary>
    public int ListingFee { get; set; } = 1;

    /// <summary>팔린 가격에서 떼는 수수료 (%, 내림 — 원장에서 없앤다).</summary>
    public int SaleFeePercent { get; set; } = 5;

    /// <summary>다음 입찰은 지금 입찰보다 이만큼(%, 최소 1 골드) 높아야 한다.</summary>
    public int MinIncrementPercent { get; set; } = 5;

    /// <summary>한 캐릭터가 동시에 올려 둘 수 있는 수.</summary>
    public int MaxListings { get; set; } = 10;

    public int PageSize { get; set; } = 20;

    /// <summary>가격 상한.</summary>
    public long MaxPrice { get; set; } = 1_000_000_000;

    /// <summary>끝난 경매를 확인해 정산하는 간격.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>끝난 경매 행을 남겨 두는 기간 (조사용 — 원장 기록은 따로 남는다).</summary>
    public TimeSpan KeepClosed { get; set; } = TimeSpan.FromDays(7);

    /// <summary>원장 응답을 못 받았을 때 같은 참조 ID 로 다시 보내는 횟수.</summary>
    public int LedgerAttempts { get; set; } = 3;

    private static readonly TimeSpan[] DefaultDurations = [TimeSpan.FromHours(2), TimeSpan.FromHours(12), TimeSpan.FromHours(24)];

    public IReadOnlyList<TimeSpan> ResolvedDurations => Durations.Count > 0 ? Durations : DefaultDurations;

    /// <summary>원장의 경매 보관 소유자 ID (올린 캐릭터마다 하나 — 올려 둔 물건 + 맡긴 최고 입찰 골드).</summary>
    public static string Owner(string sellerId) => "auction:" + sellerId;

    /// <summary>다음 입찰의 최소 금액.</summary>
    public long MinBid(long price, bool hasBid) => hasBid ? price + Math.Max(1, price * MinIncrementPercent / 100) : price;

    public long SaleFee(long price) => price * SaleFeePercent / 100;

    internal void Validate()
    {
        if (Range <= 0 || ListingFee < 0 || SaleFeePercent is < 0 or > 90 || MinIncrementPercent is < 0 or > 100 || MaxListings is < 1 or > 255 || PageSize is < 1 or > 100
            || MaxPrice is < 1 or > uint.MaxValue || SweepInterval <= TimeSpan.Zero || KeepClosed < TimeSpan.Zero || LedgerAttempts < 1 || Durations.Count > 10 || Durations.Exists(d => d <= TimeSpan.Zero))
        {
            throw new InvalidOperationException(
                "Neo:World:Auction 을 확인하세요: Range · SweepInterval · Durations > 0 (10개까지), ListingFee ≥ 0, SaleFeePercent 0~90, MinIncrementPercent 0~100, MaxListings 1~255, PageSize 1~100, MaxPrice 1~4294967295, LedgerAttempts ≥ 1.");
        }

        StorageNpcDefinition.Validate(Npcs, "Neo:World:Auction:Npcs");
    }
}

/// <summary>경매 하나.</summary>
public sealed record WorldAuction(
    string AuctionId, string SellerId, string SellerName, string ItemCode, long ItemCount, long Price, long Buyout, string? BidderId, int Bids, DateTime ExpiresAtUtc);

/// <summary>경매 올리기.</summary>
public sealed record WorldAuctionDraft(string SellerId, string SellerUserId, string SellerName, string ItemCode, long ItemCount, long StartPrice, long Buyout, TimeSpan Duration);

/// <summary>입찰하는 캐릭터.</summary>
public sealed record WorldBidder(string CharacterId, string UserId, string Name);

/// <summary>찾기 조건. <see cref="ItemCodes"/> 가 null 이면 모든 아이템.</summary>
public sealed record WorldAuctionQuery(byte Scope, string CharacterId, IReadOnlyList<string>? ItemCodes, byte Sort, int Page);

/// <summary>
/// 입찰 · 구매 · 거두기 결과. <see cref="Spent"/> 는 이 캐릭터의 골드에서 나간 양 (자기 입찰을 올리면 차액), <see cref="Price"/> 는 낸 가격 또는 최소 입찰가,
/// <see cref="Mailed"/> 는 새 우편을 받은 캐릭터 ID.
/// </summary>
public sealed record WorldAuctionOutcome(byte Code, long Price = 0, long Spent = 0, bool Closed = false, IReadOnlyList<string>? Mailed = null);

/// <summary><c>AuctionSearch.scope</c>.</summary>
public static class AuctionScopes
{
    public const byte All = 0;
    public const byte Mine = 1;
    public const byte Bids = 2;
}

/// <summary><c>AuctionSearch.sort</c>.</summary>
public static class AuctionSorts
{
    public const byte EndingSoon = 0;
    public const byte PriceLow = 1;
    public const byte PriceHigh = 2;
    public const byte Newest = 3;
}

/// <summary><c>AuctionInfo.flags</c>.</summary>
public static class AuctionFlags
{
    public const byte Mine = 1;
    public const byte HighestBidder = 2;
}

/// <summary><c>AuctionResult.action</c>.</summary>
public static class AuctionActions
{
    public const byte Search = 1;
    public const byte Create = 2;
    public const byte Bid = 3;
    public const byte Buyout = 4;
    public const byte Cancel = 5;
}

/// <summary><c>AuctionResult.code</c>.</summary>
public static class AuctionResultCodes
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
