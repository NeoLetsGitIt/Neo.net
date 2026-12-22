using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Neo.World.Auction;
using Neo.World.Protocol;
using Neo.World.Trade;

namespace Neo.World.Entry;

/// <summary>
/// 경매장 (M10, docs/MMORPG_SERVER_DESIGN.md §10). 모든 존 서버가 같은 경매장(DB)을 본다.
/// <list type="bullet">
/// <item>올리기 · 입찰 · 구매는 물건 · 골드를 바로 원장의 경매 보관으로 옮긴다 — 끝날 때 모자랄 일이 없다</item>
/// <item>받을 것(물건 · 대금 · 환불)은 모두 우편으로 간다 — 접속하지 않았거나 다른 서버에 있어도 된다</item>
/// <item>동시 입찰은 경매 행의 버전으로 하나만 들어가고, 나머지는 새 가격으로 다시 판단한다</item>
/// <item>끝난 경매는 모든 존 서버가 <see cref="WorldAuctionOptions.SweepInterval"/> 마다 찾아 정산한다 — 참조 ID 가 경매마다 하나라 한 번만</item>
/// </list>
/// </summary>
public sealed partial class WorldEntryHost
{
    /// <summary>찾기에서 볼 수 있는 가장 뒤 (행 수) — 깊은 쪽을 훑는 요청이 DB 를 오래 쓰지 않게.</summary>
    private const int MaxSearchOffset = 10_000;

    private readonly IWorldAuctionService? _auctions;
    private AuctionCatalog? _auctionCatalog;
    private Task? _auctionLoop;

    private WorldAuctionOptions AuctionOptions => _world.Auction;

    private bool AuctionEnabled => MailEnabled && _auctions is not null && AuctionOptions.Enabled;

    /// <summary>경매 요청이 끝났다 (캐릭터, 동작 <see cref="AuctionActions"/>, 코드 <see cref="AuctionResultCodes"/>, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, byte, byte, double>? AuctionHandled;

    /// <summary>이 서버가 시간이 지난 경매를 정산했다 (낙찰이면 판 가격, 유찰이면 0).</summary>
    public event Action<long>? AuctionSettled;

    internal void OnAuctionSearch(IWorldSession session, AuctionSearch search) => RunAuction(session, AuctionActions.Search, "", player => SearchAuctionsAsync(player, search));

    internal void OnAuctionCreate(IWorldSession session, AuctionCreate create) => RunAuction(session, AuctionActions.Create, "", player => CreateAuctionAsync(player, create));

    internal void OnAuctionBid(IWorldSession session, string auctionId, uint amount) => RunAuction(session, AuctionActions.Bid, auctionId, player => amount == 0
        ? Task.FromResult(new AuctionReply(AuctionResultCodes.InvalidAmount, auctionId))
        : BuyAsync(player, auctionId, bidder => _auctions!.BidAsync(auctionId, bidder, amount)));

    internal void OnAuctionBuyout(IWorldSession session, string auctionId)
        => RunAuction(session, AuctionActions.Buyout, auctionId, player => BuyAsync(player, auctionId, bidder => _auctions!.BuyoutAsync(auctionId, bidder)));

    internal void OnAuctionCancel(IWorldSession session, string auctionId) => RunAuction(session, AuctionActions.Cancel, auctionId, async player =>
    {
        var outcome = await _auctions!.CancelAsync(auctionId, player.CharacterId).ConfigureAwait(false);
        await NotifyMailAsync(outcome.Mailed ?? []).ConfigureAwait(false);
        return new AuctionReply(outcome.Code, auctionId);
    });

    private readonly record struct AuctionReply(byte Code, string AuctionId = "", long Price = 0, bool Silent = false);

    private void RunAuction(IWorldSession session, byte action, string auctionId, Func<WorldPlayer, Task<AuctionReply>> work)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        if (!AuctionEnabled || player.Character is null)
        {
            Reply(new AuctionReply(AuctionResultCodes.Unavailable, auctionId));
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var accepted = RunMarket(player, async () =>
        {
            var reply = new AuctionReply(AuctionResultCodes.Busy, auctionId);
            try
            {
                reply = await NearAsync(player, AuctionOptions.Npcs, AuctionOptions.Range).ConfigureAwait(false)
                    ? await work(player).ConfigureAwait(false)
                    : new AuctionReply(AuctionResultCodes.TooFar, auctionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "경매 요청 실패: {Character} 동작 {Action} {Auction}", player.CharacterId, action, auctionId);
            }

            if (!reply.Silent)
            {
                Reply(reply);
            }

            AuctionHandled?.Invoke(player.CharacterId, action, reply.Code, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        });
        if (!accepted)
        {
            Reply(new AuctionReply(AuctionResultCodes.Busy, auctionId));
        }

        void Reply(AuctionReply reply) => SendToPlayer(player, new AuctionResult { Action = action, Code = reply.Code, AuctionId = reply.AuctionId, Price = ToUInt(reply.Price) });
    }

    private async Task<AuctionReply> SearchAuctionsAsync(WorldPlayer player, AuctionSearch search)
    {
        if (search.Scope > AuctionScopes.Bids || search.Sort > AuctionSorts.Newest || search.Page * AuctionOptions.PageSize > MaxSearchOffset)
        {
            return new AuctionReply(AuctionResultCodes.InvalidAmount);
        }

        // 이름은 서버의 아이템 정의에서 찾아 코드로 바꾼다 (DB 는 코드만 안다)
        IReadOnlyList<string>? codes = null;
        var text = search.Text.Trim();
        if (search.ItemId != 0)
        {
            if (Combat.FindItem(search.ItemId) is not { } item)
            {
                return new AuctionReply(AuctionResultCodes.NotFound);
            }

            codes = [item.ResolvedCode];
        }
        else if (text.Length > 0)
        {
            codes = [.. Combat.Items.Where(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Select(i => i.ResolvedCode)];
        }

        var page = new AuctionPage { Scope = search.Scope, Page = search.Page };
        if (codes is null || codes.Count > 0)
        {
            var (auctions, more) = await _auctions!.SearchAsync(new WorldAuctionQuery(search.Scope, player.CharacterId, codes, search.Sort, search.Page)).ConfigureAwait(false);
            page.More = more;
            var now = _time.GetUtcNow().UtcDateTime;
            foreach (var auction in auctions)
            {
                if (Combat.FindItem(auction.ItemCode) is not { } item)
                {
                    continue; // 이 서버가 모르는 아이템
                }

                page.Auctions.Add(new AuctionInfo
                {
                    Id = auction.AuctionId,
                    SellerName = auction.SellerName,
                    ItemId = item.Id,
                    Count = ToUInt(auction.ItemCount),
                    Price = ToUInt(auction.Price),
                    MinBid = ToUInt(AuctionOptions.MinBid(auction.Price, auction.BidderId is not null)),
                    Buyout = ToUInt(auction.Buyout),
                    Bids = (ushort)Math.Min(auction.Bids, ushort.MaxValue),
                    EndsInSeconds = ToSeconds(auction.ExpiresAtUtc - now),
                    Flags = (byte)((auction.SellerId == player.CharacterId ? AuctionFlags.Mine : 0) | (auction.BidderId == player.CharacterId ? AuctionFlags.HighestBidder : 0)),
                });
            }
        }

        SendToPlayer(player, page);
        return new AuctionReply(AuctionResultCodes.Ok, Silent: true);
    }

    private async Task<AuctionReply> CreateAuctionAsync(WorldPlayer player, AuctionCreate create)
    {
        if (Combat.FindItem(create.ItemId) is not { } item)
        {
            return new AuctionReply(AuctionResultCodes.NotFound);
        }

        var durations = AuctionOptions.ResolvedDurations;
        if (create.Count == 0 || create.StartPrice == 0 || create.StartPrice > AuctionOptions.MaxPrice || create.Buyout > AuctionOptions.MaxPrice
            || (create.Buyout > 0 && create.Buyout < create.StartPrice) || create.Duration >= durations.Count)
        {
            return new AuctionReply(AuctionResultCodes.InvalidAmount);
        }

        if (!item.CanTrade)
        {
            return new AuctionReply(AuctionResultCodes.NotTradable);
        }

        if (player.Trade is not null)
        {
            return new AuctionReply(AuctionResultCodes.InTrade);
        }

        if (Owns(player, 0, [(item, create.Count)]) is var owns && owns != TradeResultCodes.Ok)
        {
            return new AuctionReply(owns == TradeResultCodes.Loading ? AuctionResultCodes.Loading : AuctionResultCodes.NotOwned);
        }

        if (AvailableGold(player) < AuctionOptions.ListingFee)
        {
            return new AuctionReply(AuctionResultCodes.NotEnoughGold);
        }

        if (AuctionOptions.ListingFee > 0 && !await _persistence!.Economy.FlushGoldAsync(player.CharacterId).ConfigureAwait(false))
        {
            return new AuctionReply(AuctionResultCodes.Busy);
        }

        var id = Guid.NewGuid();
        var draft = new WorldAuctionDraft(player.CharacterId, player.UserId, player.ChatName, item.ResolvedCode, create.Count, create.StartPrice, create.Buyout, durations[create.Duration]);
        var code = await _auctions!.CreateAsync(draft, id).ConfigureAwait(false);
        if (code != AuctionResultCodes.Ok)
        {
            return new AuctionReply(code);
        }

        ChangeBag(player, -AuctionOptions.ListingFee, new Dictionary<string, long> { [item.ResolvedCode] = create.Count }, -1);
        return new AuctionReply(AuctionResultCodes.Ok, id.ToString("N"), create.StartPrice);
    }

    /// <summary>입찰 · 즉시 구매: 모아 둔 골드를 먼저 반영하고 → 원장이 잔액을 본다 (경매 가격은 그 사이 바뀔 수 있다).</summary>
    private async Task<AuctionReply> BuyAsync(WorldPlayer player, string auctionId, Func<WorldBidder, Task<WorldAuctionOutcome>> buy)
    {
        if (player.Trade is not null)
        {
            return new AuctionReply(AuctionResultCodes.InTrade, auctionId);
        }

        if (AvailableGold(player) is null)
        {
            return new AuctionReply(AuctionResultCodes.Loading, auctionId);
        }

        if (!await _persistence!.Economy.FlushGoldAsync(player.CharacterId).ConfigureAwait(false))
        {
            return new AuctionReply(AuctionResultCodes.Busy, auctionId);
        }

        var outcome = await buy(new WorldBidder(player.CharacterId, player.UserId, player.ChatName)).ConfigureAwait(false);
        if (outcome.Code == AuctionResultCodes.Ok)
        {
            ChangeBag(player, -outcome.Spent, Characters.WorldAssets.None.Items, -1);
            await NotifyMailAsync(outcome.Mailed ?? []).ConfigureAwait(false);
        }

        return new AuctionReply(outcome.Code, auctionId, outcome.Price);
    }

    private AuctionCatalog AuctionCatalogMessage()
    {
        if (_auctionCatalog is null)
        {
            var catalog = new AuctionCatalog { ListingFee = (uint)AuctionOptions.ListingFee, SaleFeePercent = (byte)AuctionOptions.SaleFeePercent, MaxListings = (byte)AuctionOptions.MaxListings };
            catalog.Npcs.AddRange(AuctionOptions.Npcs.Select(NpcInfo));
            catalog.Durations.AddRange(AuctionOptions.ResolvedDurations.Select(ToSeconds));
            _auctionCatalog = catalog;
        }

        return _auctionCatalog;
    }

    private async Task AuctionLoopAsync(CancellationToken stopping)
    {
        const int batch = 100;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(AuctionOptions.SweepInterval, _time, stopping).ConfigureAwait(false);
                try
                {
                    IReadOnlyList<WorldAuctionOutcome> settled;
                    do
                    {
                        settled = await _auctions!.SettleAsync(batch, stopping).ConfigureAwait(false);
                        foreach (var outcome in settled)
                        {
                            AuctionSettled?.Invoke(outcome.Price);
                            await NotifyMailAsync(outcome.Mailed ?? []).ConfigureAwait(false);
                        }
                    }
                    while (settled.Count == batch);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "경매 정산 실패 — 다음에 다시");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }
}
