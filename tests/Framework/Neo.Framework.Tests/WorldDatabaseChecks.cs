// 월드 캐릭터 · 원장 DB 점검 (M4) — SQLite 파일 DB(Neo.Framework.Tests)와 DB 엔진 4종(Neo.Integration.Tests, 링크한 같은 파일)에서 같이 돈다.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;

namespace Neo.World.Tests;

/// <summary>캐릭터 테이블 + 원장을 한 DB 에 (서비스의 DbContext 와 같은 모양).</summary>
public sealed class WorldDbTestContext(DbContextOptions<WorldDbTestContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddNeoWorldCharacters();
        modelBuilder.AddNeoEconomy();
    }
}

public static class WorldDatabaseChecks
{
    /// <summary>캐릭터 저장소(이름 고유 · 상한 · 낙관적 동시성 저장)와 원장(거래 한 작업 · 골드 반영 재시도)을 확인한다.</summary>
    public static async Task RunAsync(IServiceProvider services)
    {
        var store = new EfCharacterStore<WorldDbTestContext>(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

        // ── 캐릭터: 만들기 · 이름 고유(대소문자 무시) · 계정 상한 · 목록 · 지우기
        var hero = (await store.CreateAsync("u1", "Hero_한글", 1, -1, -1, 2)).Value!;
        Assert.Equal(1, hero.Version);
        Assert.Equal(WorldCharacterErrors.NameTaken, (await store.CreateAsync("u2", "HERO_한글", 1, -1, -1, 2)).Error.Code);
        var second = (await store.CreateAsync("u1", "Second", 2, 3, 4, 2)).Value!;
        Assert.Equal(WorldCharacterErrors.Limit, (await store.CreateAsync("u1", "Third", 1, -1, -1, 2)).Error.Code);
        Assert.Equal(["Hero_한글", "Second"], (await store.ListAsync("u1")).Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.False(await store.DeleteAsync("u2", second.Id)); // 남의 캐릭터
        Assert.True(await store.DeleteAsync("u1", second.Id));
        Assert.Null(await store.GetAsync(second.Id));

        // 같은 이름을 동시에 — 하나만 (고유 인덱스 · 엔진마다 다른 키 충돌 오류 번호)
        var racing = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => store.CreateAsync("racer" + i, "Racer", 1, -1, -1, 4))));
        Assert.Single(racing, r => r.IsSuccess);
        Assert.All(racing.Where(r => !r.IsSuccess), r => Assert.Equal(WorldCharacterErrors.NameTaken, r.Error.Code));

        // ── 저장: 읽은 버전일 때만, 다르면 충돌(덮어쓰지 않음)
        var progress = new CharacterProgress { Quests = { ["q1"] = 2 }, Skills = { ["slash"] = 3 }, Equipped = { ["weapon"] = "sword.iron" }, Bound = { ["potion.small"] = 5 } };
        var saved = await store.SaveAsync(new CharacterSnapshot(hero.Id, 1, 7, 10.5f, 20.25f, 3, 1234, progress.ToJson()));
        Assert.Equal(new CharacterSaveResult(CharacterSaveStatus.Saved, 2), saved);
        Assert.Equal(new CharacterSaveResult(CharacterSaveStatus.Conflict, 2), await store.SaveAsync(new CharacterSnapshot(hero.Id, 1, 9, 0, 0, 99, 0, "{}")));
        Assert.Equal(CharacterSaveStatus.NotFound, (await store.SaveAsync(new CharacterSnapshot(second.Id, 1, 1, 0, 0, 1, 0, "{}"))).Status);
        var loaded = (await store.GetAsync(hero.Id))!;
        Assert.Equal((7, 10.5f, 20.25f, 3, 1234L, 2L), (loaded.MapId, loaded.X, loaded.Z, loaded.Level, loaded.Exp, loaded.Version));
        var back = CharacterProgress.FromJson(loaded.Progress);
        Assert.Equal(2, back.Quests["q1"]);
        Assert.Equal("sword.iron", back.Equipped["weapon"]);
        Assert.Equal(5, back.Bound["potion.small"]);

        // 같은 버전으로 동시에 저장 — 하나만 쓴다
        var writes = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Task.Run(() => store.SaveAsync(new CharacterSnapshot(hero.Id, 2, 7, i, i, 4, 0, "{}")))));
        Assert.Single(writes, w => w.Status == CharacterSaveStatus.Saved);
        Assert.Equal(3, (await store.GetAsync(hero.Id))!.Version);

        // ── 원장: 거래는 한 작업 (양쪽 모두 반영되거나 하나도 안 된다)
        var ledger = services.GetRequiredService<ILedgerService>();
        var economy = new LedgerWorldEconomy(ledger, new WorldPersistenceOptions(), NullLogger<LedgerWorldEconomy>.Instance) { ServerId = "z1" };
        Assert.True((await economy.ChangeAsync("a", "test.grant", "seed-a", [AssetChange.Currency("gold", 100), AssetChange.Item("sword", 1)])).IsSuccess);
        Assert.True((await economy.ChangeAsync("b", "test.grant", "seed-b", [AssetChange.Currency("gold", 30), AssetChange.Item("gem", 2)])).IsSuccess);

        var trade = new WorldTrade("trade-1", new WorldTradeOffer("a", 40, new Dictionary<string, long> { ["sword"] = 1 }), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["gem"] = 2 }));
        var receipt = await economy.TradeAsync(trade);
        Assert.True(receipt.IsSuccess, receipt.Error.Code);
        Assert.Equal(6, receipt.Value!.Entries.Count); // a · b 각각 gold · sword · gem — 한 작업의 원장 줄
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 70, sword: 1, gem: 0);

        // 같은 거래를 다시 — 한 번만 (Replayed)
        var again = await economy.TradeAsync(trade);
        Assert.True(again.Value!.Replayed);
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);

        // 상대가 모자라면 아무것도 바뀌지 않는다
        var broke = await economy.TradeAsync(new WorldTrade("trade-2", new WorldTradeOffer("a", 10), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["gem"] = 1 })));
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, broke.Error.Code);
        Assert.Equal("b", broke.Error.Extensions![EconomyProblemFields.Owner]);
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 70, sword: 1, gem: 0);

        // 같은 자원을 노리는 거래가 동시에 — 잔액만큼만 (b 의 sword 1개를 3번 팔려고)
        var races = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => Task.Run(() => economy.TradeAsync(
            new WorldTrade("race-" + i, new WorldTradeOffer("a", 10), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["sword"] = 1 }))))));
        Assert.Single(races, r => r.IsSuccess);
        await AssertBalancesAsync(ledger, "a", gold: 50, sword: 1, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 80, sword: 0, gem: 0);

        // ── 골드 드롭: 모아서 한 작업으로, 응답을 잃은 재시도는 한 번만
        var flaky = new LoseFirstResponse(ledger);
        var drops = new LedgerWorldEconomy(flaky, new WorldPersistenceOptions(), NullLogger<LedgerWorldEconomy>.Instance) { ServerId = "z1" };
        drops.AddGold("c", 5);
        drops.AddGold("c", 7);
        Assert.False(await drops.FlushGoldAsync("c"));      // 원장은 반영했지만 응답을 잃었다
        Assert.Equal(12, drops.PendingGold("c"));
        drops.AddGold("c", 1);                               // 그 사이 드롭은 다음 번에
        Assert.True(await drops.FlushGoldAsync("c"));       // 같은 참조 ID 로 다시 → Replayed
        Assert.Equal(12, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        Assert.True(await drops.ReleaseAsync("c"));
        Assert.Equal(13, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        Assert.Equal(0, drops.PendingGold("c"));
        // 같은 캐릭터가 이 서버에 다시 들어와 또 줍는다 (퇴장 때 계정이 내려간 뒤) — 참조 ID 가 겹치지 않아 모두 반영된다
        for (var visit = 0; visit < 2; visit++)
        {
            drops.AddGold("c", 2);
            Assert.True(await drops.ReleaseAsync("c"));
        }

        Assert.Equal(17, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        var loot = (await ledger.GetLedgerAsync("c")).Entries;
        Assert.Equal(4, loot.Count);
        Assert.All(loot, e => Assert.Matches("^z1:c:[0-9a-f]{8}\\.[0-9]+$", e.ReferenceId));
    }

    private static async Task AssertBalancesAsync(ILedgerService ledger, string owner, long gold, long sword, long gem)
    {
        Assert.Equal(gold, await ledger.GetBalanceAsync(owner, AssetKinds.Currency, "gold"));
        Assert.Equal(sword, await ledger.GetBalanceAsync(owner, AssetKinds.Item, "sword"));
        Assert.Equal(gem, await ledger.GetBalanceAsync(owner, AssetKinds.Item, "gem"));
    }

    /// <summary>첫 작업은 원장에 반영한 뒤 응답을 잃는다 (네트워크 끊김 · 시간 초과를 흉내).</summary>
    private sealed class LoseFirstResponse(ILedgerService inner) : ILedgerService
    {
        private int _calls;

        public async Task<Result<LedgerReceiptDto>> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken = default)
        {
            var result = await inner.ApplyAsync(operation, cancellationToken);
            if (Interlocked.Increment(ref _calls) == 1)
            {
                throw new TimeoutException("응답을 잃었다");
            }

            return result;
        }

        public Task<WalletDto> GetWalletAsync(string ownerId, CancellationToken cancellationToken = default) => inner.GetWalletAsync(ownerId, cancellationToken);

        public Task<long> GetBalanceAsync(string ownerId, string kind, string code, CancellationToken cancellationToken = default) => inner.GetBalanceAsync(ownerId, kind, code, cancellationToken);

        public Task<LedgerPageDto> GetLedgerAsync(string ownerId, long? before = null, int take = 50, CancellationToken cancellationToken = default) => inner.GetLedgerAsync(ownerId, before, take, cancellationToken);
    }
}
