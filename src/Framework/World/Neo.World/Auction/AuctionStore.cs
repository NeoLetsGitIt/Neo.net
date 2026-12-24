using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Economy.Contracts;
using Neo.Economy;
using Neo.World.Characters;
using Neo.World.Mail;
using Neo.World.Protocol;

namespace Neo.World.Auction;

/// <summary>경매 (테이블 <c>NeoWorldAuctions</c>). 물건과 최고 입찰 골드의 실물은 원장(소유자 <c>auction:{올린 캐릭터}</c>)에 있다.</summary>
public sealed class NeoWorldAuction
{
    public const byte Active = 1;
    public const byte Sold = 2;
    public const byte Expired = 3;
    public const byte Cancelled = 4;

    public Guid Id { get; set; }

    public byte Status { get; set; }

    public string SellerId { get; set; } = string.Empty;

    public string SellerUserId { get; set; } = string.Empty;

    public string SellerName { get; set; } = string.Empty;

    public string ItemCode { get; set; } = string.Empty;

    public long ItemCount { get; set; }

    /// <summary>지금 가격 (입찰이 없으면 시작가, 팔렸으면 판 가격).</summary>
    public long Price { get; set; }

    /// <summary>즉시 구매가 (0 = 없음).</summary>
    public long Buyout { get; set; }

    /// <summary>최고 입찰자 (팔렸으면 산 사람).</summary>
    public string? BidderId { get; set; }

    public string BidderName { get; set; } = string.Empty;

    public int Bids { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    /// <summary>낙관적 동시성 토큰 (입찰 · 끝내기마다 +1).</summary>
    public long Version { get; set; }

    internal WorldAuction ToAuction() => new(Id.ToString("N"), SellerId, SellerName, ItemCode, ItemCount, Price, Buyout, BidderId, Bids, ExpiresAtUtc);
}

/// <summary>경매 테이블 모델.</summary>
public static class AuctionStoreModel
{
    /// <summary>경매 테이블(<c>NeoWorldAuctions</c>)을 DbContext 모델에 넣는다 (<c>AddNeoWorldMail()</c> · 원장과 같은 DbContext 에).</summary>
    public static ModelBuilder AddNeoWorldAuctions(this ModelBuilder builder)
    {
        builder.Entity<NeoWorldAuction>(b =>
        {
            b.ToTable("NeoWorldAuctions");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.SellerId).IsRequired().HasMaxLength(64);
            b.Property(x => x.SellerUserId).IsRequired().HasMaxLength(128);
            b.Property(x => x.SellerName).IsRequired().HasMaxLength(32);
            b.Property(x => x.ItemCode).IsRequired().HasMaxLength(64);
            b.Property(x => x.BidderId).HasMaxLength(64);
            b.Property(x => x.BidderName).IsRequired().HasMaxLength(32);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasIndex(x => new { x.Status, x.ExpiresAtUtc });
            b.HasIndex(x => new { x.Status, x.ItemCode, x.Price });
            b.HasIndex(x => new { x.SellerId, x.Status });
            b.HasIndex(x => new { x.BidderId, x.Status });
        });
        return builder;
    }
}

/// <summary>경매장. 바꾸기는 모두 경매 행 · 우편 행 · 원장을 한 트랜잭션으로 쓴다. 코드는 <see cref="AuctionResultCodes"/>.</summary>
public interface IWorldAuctionService
{
    /// <summary>올린다: 물건을 경매 보관으로 옮기고 올리는 값을 없앤다. <paramref name="auctionId"/> 가 참조 ID.</summary>
    Task<byte> CreateAsync(WorldAuctionDraft draft, Guid auctionId, CancellationToken cancellationToken = default);

    /// <summary>입찰 — 골드를 맡기고 밀려난 사람에게 우편으로 돌려준다. 즉시 구매가 이상이면 즉시 구매.</summary>
    Task<WorldAuctionOutcome> BidAsync(string auctionId, WorldBidder bidder, long amount, CancellationToken cancellationToken = default);

    Task<WorldAuctionOutcome> BuyoutAsync(string auctionId, WorldBidder buyer, CancellationToken cancellationToken = default);

    /// <summary>거둔다 (올린 캐릭터, 입찰이 없을 때).</summary>
    Task<WorldAuctionOutcome> CancelAsync(string auctionId, string sellerId, CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<WorldAuction> Auctions, bool More)> SearchAsync(WorldAuctionQuery query, CancellationToken cancellationToken = default);

    /// <summary>열린 경매에 올렸거나 최고 입찰자다 (캐릭터를 지우기 전에 본다).</summary>
    Task<bool> IsInvolvedAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 시간이 지난 경매를 정산한다 (낙찰 → 물건 · 대금 우편, 유찰 → 물건 우편). 이번에 끝낸 것마다 결과. 서버 여러 대가 동시에 불러도 한 번만 정산된다.
    /// </summary>
    Task<IReadOnlyList<WorldAuctionOutcome>> SettleAsync(int max = 100, CancellationToken cancellationToken = default);
}

/// <summary>EF Core 경매장 (DB 엔진 4종 · SQLite). TContext 는 원장 · 우편과 같은 DbContext.</summary>
public sealed class EfAuctionService<TContext>(
    IServiceScopeFactory scopes, ILedgerService ledger, IOptions<WorldOptions> options, TimeProvider time, ILogger<EfAuctionService<TContext>> logger)
    : IWorldAuctionService where TContext : DbContext
{
    /// <summary>동시 입찰로 행이 바뀌었을 때 다시 읽고 다시 하는 횟수.</summary>
    private const int Attempts = 8;

    private WorldAuctionOptions Options => options.Value.Auction;

    private string GoldCode => options.Value.Persistence.GoldCode;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<byte> CreateAsync(WorldAuctionDraft draft, Guid auctionId, CancellationToken cancellationToken = default)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            if (await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldAuction>()
                .CountAsync(a => a.SellerId == draft.SellerId && a.Status == NeoWorldAuction.Active, cancellationToken).ConfigureAwait(false) >= Options.MaxListings)
            {
                return AuctionResultCodes.TooManyListings;
            }
        }

        var now = Now;
        var operation = new WorldAssetMoves()
            .Move(draft.SellerId, WorldAuctionOptions.Owner(draft.SellerId), AssetKinds.Item, draft.ItemCode, draft.ItemCount)
            .Move(draft.SellerId, null, AssetKinds.Currency, GoldCode, Options.ListingFee)
            .ToOperation(draft.SellerId, WorldLedgerReasons.Auction, $"auction-create:{auctionId:N}", (db, _) =>
            {
                db.Set<NeoWorldAuction>().Add(new NeoWorldAuction
                {
                    Id = auctionId, Status = NeoWorldAuction.Active, SellerId = draft.SellerId, SellerUserId = draft.SellerUserId, SellerName = draft.SellerName,
                    ItemCode = draft.ItemCode, ItemCount = draft.ItemCount, Price = draft.StartPrice, Buyout = draft.Buyout,
                    CreatedAtUtc = now, ExpiresAtUtc = now + draft.Duration, Version = 1,
                });
                return Task.CompletedTask;
            });
        return await ApplyAsync(operation, cancellationToken).ConfigureAwait(false) switch
        {
            WorldLedgerOutcome.Applied or WorldLedgerOutcome.Replayed => AuctionResultCodes.Ok,
            WorldLedgerOutcome.Insufficient => AuctionResultCodes.NotOwned,
            _ => AuctionResultCodes.Busy,
        };
    }

    public Task<WorldAuctionOutcome> BidAsync(string auctionId, WorldBidder bidder, long amount, CancellationToken cancellationToken = default)
        => ChangeAsync(auctionId, auction =>
        {
            if (auction.SellerUserId == bidder.UserId)
            {
                return Refuse(AuctionResultCodes.Self);
            }

            var min = Options.MinBid(auction.Price, auction.BidderId is not null);
            if (auction.Buyout > 0 && amount >= auction.Buyout)
            {
                return Buy(auction, bidder);
            }

            return amount < min || amount > Options.MaxPrice ? Refuse(AuctionResultCodes.BidTooLow, min) : Raise(auction, bidder, amount);
        }, cancellationToken);

    public Task<WorldAuctionOutcome> BuyoutAsync(string auctionId, WorldBidder buyer, CancellationToken cancellationToken = default)
        => ChangeAsync(auctionId, auction => auction.SellerUserId == buyer.UserId ? Refuse(AuctionResultCodes.Self)
            : auction.Buyout == 0 ? Refuse(AuctionResultCodes.NoBuyout)
            : Buy(auction, buyer), cancellationToken);

    public Task<WorldAuctionOutcome> CancelAsync(string auctionId, string sellerId, CancellationToken cancellationToken = default)
        => ChangeAsync(auctionId, auction => auction.SellerId != sellerId ? Refuse(AuctionResultCodes.NotSeller)
            : auction.BidderId is not null ? Refuse(AuctionResultCodes.HasBids)
            : GiveBack(auction, NeoWorldAuction.Cancelled, MailKinds.AuctionCancelled, $"auction-cancel:{auction.Id:N}"), cancellationToken);

    public async Task<(IReadOnlyList<WorldAuction> Auctions, bool More)> SearchAsync(WorldAuctionQuery query, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var now = Now;
        var rows = scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldAuction>().AsNoTracking().Where(a => a.Status == NeoWorldAuction.Active && a.ExpiresAtUtc > now);
        rows = query.Scope switch
        {
            AuctionScopes.Mine => rows.Where(a => a.SellerId == query.CharacterId),
            AuctionScopes.Bids => rows.Where(a => a.BidderId == query.CharacterId),
            _ => rows,
        };
        if (query.ItemCodes is { } codes)
        {
            rows = codes.Count == 1 && codes[0] is var only ? rows.Where(a => a.ItemCode == only) : rows.Where(a => codes.Contains(a.ItemCode));
        }

        rows = query.Sort switch
        {
            AuctionSorts.PriceLow => rows.OrderBy(a => a.Price).ThenBy(a => a.Id),
            AuctionSorts.PriceHigh => rows.OrderByDescending(a => a.Price).ThenBy(a => a.Id),
            AuctionSorts.Newest => rows.OrderByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id),
            _ => rows.OrderBy(a => a.ExpiresAtUtc).ThenBy(a => a.Id),
        };
        var size = Options.PageSize;
        var page = await rows.Skip(query.Page * size).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return ([.. page.Take(size).Select(a => a.ToAuction())], page.Count > size);
    }

    public async Task<bool> IsInvolvedAsync(string characterId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var auctions = scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldAuction>();
        return await auctions.AnyAsync(a => a.SellerId == characterId && a.Status == NeoWorldAuction.Active, cancellationToken).ConfigureAwait(false)
            || await auctions.AnyAsync(a => a.BidderId == characterId && a.Status == NeoWorldAuction.Active, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WorldAuctionOutcome>> SettleAsync(int max = 100, CancellationToken cancellationToken = default)
    {
        var now = Now;
        List<NeoWorldAuction> ended;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var auctions = scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldAuction>();
            ended = await auctions.AsNoTracking().Where(a => a.Status == NeoWorldAuction.Active && a.ExpiresAtUtc <= now)
                .OrderBy(a => a.ExpiresAtUtc).Take(max).ToListAsync(cancellationToken).ConfigureAwait(false);
            var old = now - Options.KeepClosed;
            await auctions.Where(a => a.Status != NeoWorldAuction.Active && a.ClosedAtUtc < old).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        var outcomes = new List<WorldAuctionOutcome>();
        foreach (var auction in ended)
        {
            try
            {
                // 끝난 경매에는 더 입찰할 수 없으므로 참조 ID 는 경매마다 하나 — 다른 서버가 먼저 정산했으면 Replayed · Changed 로 지나간다
                var plan = auction.BidderId is null
                    ? GiveBack(auction, NeoWorldAuction.Expired, MailKinds.AuctionExpired, $"auction-settle:{auction.Id:N}")
                    : Settle(auction);
                if (await ApplyAsync(plan.Operation!, cancellationToken).ConfigureAwait(false) == WorldLedgerOutcome.Applied)
                {
                    outcomes.Add(plan.Outcome);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "경매 정산 실패: {Auction} — 다음에 다시", auction.Id);
            }
        }

        return outcomes;
    }

    // ── 계획: 읽은 경매 위에서 원장 작업 하나를 만든다 ─────────────

    private sealed record Plan(WorldAuctionOutcome Outcome, LedgerOperation? Operation);

    private static Plan Refuse(byte code, long price = 0) => new(new WorldAuctionOutcome(code, price), null);

    private static string Reference(string action, NeoWorldAuction auction) => $"{action}:{auction.Id:N}:{Guid.NewGuid():N}";

    private Plan Raise(NeoWorldAuction auction, WorldBidder bidder, long amount)
    {
        var escrow = WorldAuctionOptions.Owner(auction.SellerId);
        var moves = new WorldAssetMoves().Move(bidder.CharacterId, escrow, AssetKinds.Currency, GoldCode, amount);
        List<NeoWorldMail> mails = [];
        Refund(auction, bidder, moves, mails);
        var operation = moves.ToOperation(bidder.CharacterId, WorldLedgerReasons.Auction, Reference("auction-bid", auction), Save(auction, mails, row =>
        {
            row.Price = amount;
            row.BidderId = bidder.CharacterId;
            row.BidderName = bidder.Name;
            row.Bids++;
        }));
        return new Plan(new WorldAuctionOutcome(AuctionResultCodes.Ok, amount, amount - OwnBid(auction, bidder), false, Recipients(mails)), operation);
    }

    private Plan Buy(NeoWorldAuction auction, WorldBidder buyer)
    {
        var escrow = WorldAuctionOptions.Owner(auction.SellerId);
        var moves = new WorldAssetMoves().Move(buyer.CharacterId, escrow, AssetKinds.Currency, GoldCode, auction.Buyout);
        List<NeoWorldMail> mails = [];
        Refund(auction, buyer, moves, mails);
        Deliver(auction, buyer.CharacterId, buyer.Name, auction.Buyout, moves, mails);
        var operation = moves.ToOperation(buyer.CharacterId, WorldLedgerReasons.Auction, Reference("auction-buyout", auction), Save(auction, mails, row =>
        {
            row.Price = auction.Buyout;
            row.BidderId = buyer.CharacterId;
            row.BidderName = buyer.Name;
            Close(row, NeoWorldAuction.Sold);
        }));
        return new Plan(new WorldAuctionOutcome(AuctionResultCodes.Ok, auction.Buyout, auction.Buyout - OwnBid(auction, buyer), true, Recipients(mails)), operation);
    }

    /// <summary>시간이 지나 최고 입찰자가 낙찰받는다 (골드는 이미 맡겨져 있다).</summary>
    private Plan Settle(NeoWorldAuction auction)
    {
        var moves = new WorldAssetMoves();
        List<NeoWorldMail> mails = [];
        Deliver(auction, auction.BidderId!, auction.BidderName, auction.Price, moves, mails);
        var operation = moves.ToOperation(WorldAuctionOptions.Owner(auction.SellerId), WorldLedgerReasons.Auction, $"auction-settle:{auction.Id:N}", Save(auction, mails, row => Close(row, NeoWorldAuction.Sold)));
        return new Plan(new WorldAuctionOutcome(AuctionResultCodes.Ok, auction.Price, 0, true, Recipients(mails)), operation);
    }

    /// <summary>유찰 · 거두기 — 물건을 올린 사람에게 우편으로.</summary>
    private Plan GiveBack(NeoWorldAuction auction, byte status, byte kind, string reference)
    {
        var escrow = WorldAuctionOptions.Owner(auction.SellerId);
        var moves = new WorldAssetMoves();
        List<NeoWorldMail> mails = [];
        Mail(auction, kind, auction.SellerId, auction.SellerName, ItemOf(auction), escrow, moves, mails);
        return new Plan(new WorldAuctionOutcome(AuctionResultCodes.Ok, 0, 0, true, Recipients(mails)),
            moves.ToOperation(escrow, WorldLedgerReasons.Auction, reference, Save(auction, mails, row => Close(row, status))));
    }

    /// <summary>앞 입찰 골드를 돌려준다 — 다른 사람이면 우편으로, 자기 입찰을 올리는 것이면 바로 (차액만 나간다).</summary>
    private void Refund(NeoWorldAuction auction, WorldBidder next, WorldAssetMoves moves, List<NeoWorldMail> mails)
    {
        if (auction.BidderId is not { } previous)
        {
            return;
        }

        var escrow = WorldAuctionOptions.Owner(auction.SellerId);
        if (previous == next.CharacterId)
        {
            moves.Move(escrow, previous, AssetKinds.Currency, GoldCode, auction.Price);
        }
        else
        {
            Mail(auction, MailKinds.AuctionOutbid, previous, auction.BidderName, new WorldAssets(auction.Price, WorldAssets.None.Items), escrow, moves, mails);
        }
    }

    /// <summary>물건은 산 사람에게, 수수료를 뺀 대금은 올린 사람에게 우편으로. 수수료는 없앤다.</summary>
    private void Deliver(NeoWorldAuction auction, string buyerId, string buyerName, long price, WorldAssetMoves moves, List<NeoWorldMail> mails)
    {
        var escrow = WorldAuctionOptions.Owner(auction.SellerId);
        var fee = Options.SaleFee(price);
        Mail(auction, MailKinds.AuctionWon, buyerId, buyerName, ItemOf(auction), escrow, moves, mails);
        Mail(auction, MailKinds.AuctionSold, auction.SellerId, auction.SellerName, new WorldAssets(price - fee, WorldAssets.None.Items), escrow, moves, mails);
        moves.Move(escrow, null, AssetKinds.Currency, GoldCode, fee);
    }

    private void Mail(NeoWorldAuction auction, byte kind, string recipientId, string recipientName, WorldAssets assets, string from, WorldAssetMoves moves, List<NeoWorldMail> mails)
    {
        var mail = NeoWorldMail.Create(Guid.NewGuid(), kind, recipientId, recipientName, assets, Now, options.Value.Mail.Lifetime);
        mail.AboutCode = auction.ItemCode;
        mail.AboutCount = auction.ItemCount;
        mails.Add(mail);
        moves.Move(from, WorldMailOptions.Owner(recipientId), GoldCode, assets);
    }

    private static WorldAssets ItemOf(NeoWorldAuction auction) => new(0, new Dictionary<string, long> { [auction.ItemCode] = auction.ItemCount });

    private static long OwnBid(NeoWorldAuction auction, WorldBidder bidder) => auction.BidderId == bidder.CharacterId ? auction.Price : 0;

    private static string[] Recipients(List<NeoWorldMail> mails) => [.. mails.Select(m => m.RecipientId).Distinct()];

    private void Close(NeoWorldAuction row, byte status)
    {
        row.Status = status;
        row.ClosedAtUtc = Now;
    }

    /// <summary>원장과 같은 트랜잭션에: 경매 행(읽은 버전 그대로일 때만)과 우편들.</summary>
    private static Func<DbContext, CancellationToken, Task> Save(NeoWorldAuction seen, List<NeoWorldMail> mails, Action<NeoWorldAuction> change) => async (db, ct) =>
    {
        var row = await db.Set<NeoWorldAuction>().FirstOrDefaultAsync(a => a.Id == seen.Id, ct).ConfigureAwait(false);
        if (row is null || row.Version != seen.Version || row.Status != NeoWorldAuction.Active)
        {
            throw new WorldRowChangedException();
        }

        change(row);
        row.Version++;
        db.Set<NeoWorldMail>().AddRange(mails);
    };

    /// <summary>열린 경매를 읽어 계획을 세우고 반영한다 — 그 사이 다른 입찰이 들어왔으면 다시 읽어 다시.</summary>
    private async Task<WorldAuctionOutcome> ChangeAsync(string auctionId, Func<NeoWorldAuction, Plan> decide, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(auctionId, "N", out var id))
        {
            return new WorldAuctionOutcome(AuctionResultCodes.NotFound);
        }

        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var auction = await FindAsync(id, cancellationToken).ConfigureAwait(false);
            if (auction is null || auction.Status != NeoWorldAuction.Active || auction.ExpiresAtUtc <= Now)
            {
                return new WorldAuctionOutcome(AuctionResultCodes.NotFound);
            }

            var plan = decide(auction);
            if (plan.Operation is null)
            {
                return plan.Outcome;
            }

            switch (await ApplyAsync(plan.Operation, cancellationToken).ConfigureAwait(false))
            {
                case WorldLedgerOutcome.Applied:
                    return plan.Outcome;
                // 다른 입찰 · 구매가 먼저 들어가면 원장은 행보다 경매 보관의 잔액 부족을 먼저 볼 수 있다 — 행이 그대로일 때만 골드가 모자란 것
                case WorldLedgerOutcome.Insufficient when (await FindAsync(id, cancellationToken).ConfigureAwait(false))?.Version == auction.Version:
                    return new WorldAuctionOutcome(AuctionResultCodes.NotEnoughGold, plan.Outcome.Price);
                case WorldLedgerOutcome.Insufficient:
                case WorldLedgerOutcome.Changed:
                    await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5, 25) * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    return new WorldAuctionOutcome(AuctionResultCodes.Busy);
            }
        }

        return new WorldAuctionOutcome(AuctionResultCodes.Busy);
    }

    private async Task<NeoWorldAuction?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<NeoWorldAuction>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
    }

    private Task<WorldLedgerOutcome> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken)
        => WorldLedger.ApplyAsync(ledger, operation, Options.LedgerAttempts, logger, cancellationToken);
}
