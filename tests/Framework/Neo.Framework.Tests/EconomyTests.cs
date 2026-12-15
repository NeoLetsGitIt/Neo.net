using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Economy.Outbox;
using Neo.Infrastructure.Messaging;

namespace Neo.Framework.Tests;

/// <summary>원장 · 아웃박스 테스트용 DbContext.</summary>
public sealed class EconomyTestDbContext(DbContextOptions<EconomyTestDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddNeoEconomy();
        modelBuilder.AddNeoOutbox();
        modelBuilder.Entity<Purchase>().ToTable("Purchases");
    }
}

/// <summary>원장과 같은 저장으로 넣는 게임 데이터 (AlsoSave 확인용).</summary>
public sealed class Purchase
{
    public int Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public string Item { get; set; } = string.Empty;
}

public sealed record ItemBought : IntegrationEvent
{
    public string OwnerId { get; init; } = string.Empty;

    public string Item { get; init; } = string.Empty;
}

/// <summary>파일 SQLite 위의 원장 · 아웃박스 (여러 연결이 동시에 쓰는 실제 경합).</summary>
internal sealed class EconomyFixture : IAsyncDisposable
{
    private readonly string _path;

    private EconomyFixture(ServiceProvider services, string path)
    {
        Services = services;
        _path = path;
    }

    public ServiceProvider Services { get; }

    public ILedgerService Ledger => Services.GetRequiredService<ILedgerService>();

    public static async Task<EconomyFixture> CreateAsync(Action<EconomyOptions>? economy = null, Action<OutboxOptions>? outbox = null, Action<IServiceCollection>? services = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"neo-economy-{Guid.NewGuid():N}.db");
        // 연결 풀을 쓰지 않는다: 같은 행에 동시 쓰기 · 충돌이 몰리면 Microsoft.Data.Sqlite 풀이 정리되지 않은 연결(열린 트랜잭션 · 끝나지 않은 문장)을
        // 다음 요청에 내주는 일이 드물게 생긴다 (6개 병렬 300회에 7번 — "cannot start a transaction within a transaction" 등). 끄면 300회 0번.
        var connection = Connection(path);
        var collection = new ServiceCollection();
        collection.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        collection.AddNeoDbContext<EconomyTestDbContext>((_, o) => o.UseSqlite(connection));
        collection.AddNeoEconomy<EconomyTestDbContext>(configure: o =>
        {
            o.MaxConcurrencyRetries = 200;
            economy?.Invoke(o);
        });
        collection.AddNeoOutbox<EconomyTestDbContext>(configure: o =>
        {
            o.RunPublisher = false;   // 테스트가 ProcessOnceAsync 를 직접 부른다
            outbox?.Invoke(o);
        });
        services?.Invoke(collection);
        var provider = collection.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EconomyTestDbContext>();
            await db.Database.EnsureCreatedAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        }
        return new EconomyFixture(provider, path);
    }

    public async Task<T> QueryAsync<T>(Func<EconomyTestDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<EconomyTestDbContext>());
    }

    /// <summary>
    /// 테스트 DB 연결 문자열 — 풀 없이. (예전에는 끝날 때 SqliteConnection.ClearAllPools() 를 불렀는데, 병렬로 도는 다른 테스트 클래스가
    /// 쓰던 연결의 네이티브 핸들까지 닫아 ObjectDisposedException(SQLitePCL.sqlite3)이 났다 — 풀이 없으니 비울 것도 없다.)
    /// </summary>
    public static string Connection(string path) => new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 60, Pooling = false }.ToString();

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }
}

public sealed class LedgerTests
{
    private static LedgerOperation Op(string owner, string reason, string reference, params AssetChange[] changes) => new(owner, reason, reference, changes);

    [Fact]
    public async Task Grants_and_spends_with_running_balance_and_history()
    {
        await using var f = await EconomyFixture.CreateAsync();

        var grant = await f.Ledger.ApplyAsync(Op("u1", "quest.reward", "q-1", AssetChange.Currency("gold", 100), AssetChange.Item("potion", 3)));
        Assert.True(grant.IsSuccess);
        Assert.False(grant.Value!.Replayed);
        var buy = await f.Ledger.ApplyAsync(Op("u1", "shop.purchase", "order-1", AssetChange.Currency("gold", -30), AssetChange.Item("sword", 1)));
        Assert.True(buy.IsSuccess);
        Assert.Equal([70L, 1L], buy.Value!.Entries.Select(e => e.BalanceAfter));

        var wallet = await f.Ledger.GetWalletAsync("u1");
        Assert.Equal([new BalanceDto("currency", "gold", 70)], wallet.Currencies);
        Assert.Equal([new BalanceDto("item", "potion", 3), new BalanceDto("item", "sword", 1)], wallet.Items);
        Assert.Equal(70, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
        Assert.Equal(0, await f.Ledger.GetBalanceAsync("u2", AssetKinds.Currency, "gold"));

        var page = await f.Ledger.GetLedgerAsync("u1", take: 3);
        Assert.Equal(3, page.Entries.Count);
        Assert.Equal(["sword", "gold", "potion"], page.Entries.Select(e => e.Code));   // 최근 것부터
        Assert.Equal("shop.purchase", page.Entries[0].Reason);
        Assert.NotNull(page.NextBefore);
        var rest = await f.Ledger.GetLedgerAsync("u1", page.NextBefore, 3);
        Assert.Equal(["gold"], rest.Entries.Select(e => e.Code));
        Assert.Null(rest.NextBefore);
    }

    [Fact]
    public async Task Insufficient_balance_changes_nothing()
    {
        await using var f = await EconomyFixture.CreateAsync();
        await f.Ledger.ApplyAsync(Op("u1", "grant", "g1", AssetChange.Currency("gold", 20)));

        var result = await f.Ledger.ApplyAsync(Op("u1", "shop.purchase", "o1", AssetChange.Item("sword", 1), AssetChange.Currency("gold", -50)));
        Assert.False(result.IsSuccess);
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal("gold", result.Error.Extensions![EconomyProblemFields.Code]);
        Assert.Equal(50L, result.Error.Extensions[EconomyProblemFields.Required]);
        Assert.Equal(20L, result.Error.Extensions[EconomyProblemFields.Available]);

        // 모두 함께 — 칼도 들어오지 않고, 작업 기록도 없다 (같은 참조 ID 로 다시 시도할 수 있다)
        Assert.Equal(0, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Item, "sword"));
        Assert.Equal(1, await f.QueryAsync(db => db.Set<NeoLedgerOperation>().CountAsync()));
        await f.Ledger.ApplyAsync(Op("u1", "grant", "g2", AssetChange.Currency("gold", 30)));
        Assert.True((await f.Ledger.ApplyAsync(Op("u1", "shop.purchase", "o1", AssetChange.Item("sword", 1), AssetChange.Currency("gold", -50)))).IsSuccess);
        Assert.Equal(0, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
    }

    [Fact]
    public async Task Same_reference_is_applied_once()
    {
        await using var f = await EconomyFixture.CreateAsync();
        var first = await f.Ledger.ApplyAsync(Op("u1", "iap", "txn-9", AssetChange.Currency("gem", 500)));
        var again = await f.Ledger.ApplyAsync(Op("u1", "iap", "txn-9", AssetChange.Currency("gem", 500)));

        Assert.True(again.Value!.Replayed);
        Assert.Equal(first.Value!.OperationId, again.Value.OperationId);
        Assert.Equal(first.Value.Entries, again.Value.Entries);
        Assert.Equal(500, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gem"));

        var different = await f.Ledger.ApplyAsync(Op("u1", "iap", "txn-9", AssetChange.Currency("gem", 5000)));
        Assert.Equal(EconomyErrorCodes.ReferenceConflict, different.Error.Code);

        // 사유 · 소유자가 다르면 다른 작업
        Assert.False((await f.Ledger.ApplyAsync(Op("u1", "event", "txn-9", AssetChange.Currency("gem", 1)))).Value!.Replayed);
        Assert.False((await f.Ledger.ApplyAsync(Op("u2", "iap", "txn-9", AssetChange.Currency("gem", 500)))).Value!.Replayed);
        Assert.Equal(501, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gem"));
    }

    [Fact]
    public async Task Concurrent_deductions_never_go_negative()
    {
        await using var f = await EconomyFixture.CreateAsync();
        await f.Ledger.ApplyAsync(Op("u1", "grant", "start", AssetChange.Currency("gold", 100)));

        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(()
            => f.Ledger.ApplyAsync(Op("u1", "shop.purchase", "o" + i, AssetChange.Currency("gold", -10), AssetChange.Item("arrow", 1))))));

        Assert.Equal(10, results.Count(r => r.IsSuccess));
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(EconomyErrorCodes.InsufficientBalance, r.Error.Code));
        Assert.Equal(0, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
        Assert.Equal(10, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Item, "arrow"));

        // 원장의 잔액 흐름이 끊기지 않는다: 차감 10번이 90, 80, … 0 을 하나씩 남긴다
        var after = await f.QueryAsync(db => db.Set<NeoLedgerEntry>().Where(e => e.Code == "gold" && e.Delta < 0).OrderBy(e => e.Id).Select(e => e.BalanceAfter).ToListAsync());
        Assert.Equal(Enumerable.Range(0, 10).Select(i => 90L - (i * 10)), after);
    }

    [Fact]
    public async Task Concurrent_first_grants_and_duplicate_requests_are_safe()
    {
        await using var f = await EconomyFixture.CreateAsync();

        // 잔액 행이 없는 상태에서 동시에 처음 지급 — 행을 동시에 만들려다 한쪽이 실패해도 다시 읽어 더한다
        var grants = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(()
            => f.Ledger.ApplyAsync(Op("new-user", "login.bonus", "day-" + i, AssetChange.Currency("gold", 5))))));
        Assert.All(grants, r => Assert.True(r.IsSuccess));
        Assert.Equal(100, await f.Ledger.GetBalanceAsync("new-user", AssetKinds.Currency, "gold"));

        // 같은 요청이 동시에 여러 번 — 한 번만 반영되고 나머지는 같은 결과를 받는다
        var same = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(()
            => f.Ledger.ApplyAsync(Op("new-user", "iap", "txn-1", AssetChange.Currency("gem", 100))))));
        Assert.All(same, r => Assert.True(r.IsSuccess));
        Assert.Single(same, r => !r.Value!.Replayed);
        Assert.Single(same.Select(r => r.Value!.OperationId).Distinct());
        Assert.Equal(100, await f.Ledger.GetBalanceAsync("new-user", AssetKinds.Currency, "gem"));
    }

    [Fact]
    public async Task Busy_after_retries_are_exhausted()
    {
        await using var f = await EconomyFixture.CreateAsync(o => o.MaxConcurrencyRetries = 0);
        await f.Ledger.ApplyAsync(Op("u1", "grant", "start", AssetChange.Currency("gold", 1000)));
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(()
            => f.Ledger.ApplyAsync(Op("u1", "spend", "s" + i, AssetChange.Currency("gold", -1))))));

        // 재시도 없이 경합하면 일부는 busy — 반영된 것만큼만 줄어든다
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(EconomyErrorCodes.Busy, r.Error.Code));
        Assert.Equal(1000 - results.Count(r => r.IsSuccess), await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
    }

    [Fact]
    public async Task Validates_operations()
    {
        await using var f = await EconomyFixture.CreateAsync(o => o.MaxChangesPerOperation = 2);

        async Task<IReadOnlyDictionary<string, string[]>> Invalid(LedgerOperation op)
        {
            var result = await f.Ledger.ApplyAsync(op);
            Assert.Equal(ErrorType.Validation, result.Error.Type);
            return result.Error.Details!;
        }

        Assert.Contains("ownerId", (await Invalid(Op("", "r", "x", AssetChange.Currency("gold", 1)))).Keys);
        Assert.Contains("reason", (await Invalid(Op("u", "bad reason", "x", AssetChange.Currency("gold", 1)))).Keys);
        Assert.Contains("referenceId", (await Invalid(Op("u", "r", new string('x', 129), AssetChange.Currency("gold", 1)))).Keys);
        Assert.Contains("changes", (await Invalid(Op("u", "r", "x"))).Keys);
        Assert.Contains("changes", (await Invalid(Op("u", "r", "x", AssetChange.Currency("a", 1), AssetChange.Currency("b", 1), AssetChange.Currency("c", 1)))).Keys);
        Assert.Contains("changes[0].kind", (await Invalid(Op("u", "r", "x", new AssetChange("coin", "gold", 1)))).Keys);
        Assert.Contains("changes[0].code", (await Invalid(Op("u", "r", "x", AssetChange.Currency("gold coin", 1)))).Keys);
        Assert.Contains("changes[0].delta", (await Invalid(Op("u", "r", "x", AssetChange.Currency("gold", 0)))).Keys);
        Assert.Contains("changes[1]", (await Invalid(Op("u", "r", "x", AssetChange.Currency("gold", 1), AssetChange.Currency("gold", 2)))).Keys);

        await f.Ledger.ApplyAsync(Op("u", "r", "big", AssetChange.Currency("gold", long.MaxValue)));
        Assert.Equal(EconomyErrorCodes.Overflow, (await f.Ledger.ApplyAsync(Op("u", "r", "more", AssetChange.Currency("gold", 1)))).Error.Code);
    }

    [Fact]
    public async Task Also_save_and_events_share_the_transaction()
    {
        await using var f = await EconomyFixture.CreateAsync(o => o.PublishOperationEvents = true);
        await f.Ledger.ApplyAsync(Op("u1", "grant", "g", AssetChange.Currency("gold", 10)));

        LedgerOperation Buy(string reference, long price)
        {
            var op = new LedgerOperation("u1", "shop.purchase", reference, [AssetChange.Currency("gold", -price)])
            {
                AlsoSave = (db, _) =>
                {
                    db.Set<Purchase>().Add(new Purchase { OwnerId = "u1", Item = "sword" });
                    return Task.CompletedTask;
                },
            };
            op.Events.Add(new ItemBought { OwnerId = "u1", Item = "sword" });
            return op;
        }

        Assert.True((await f.Ledger.ApplyAsync(Buy("o1", 10))).IsSuccess);
        Assert.False((await f.Ledger.ApplyAsync(Buy("o2", 10))).IsSuccess);   // 잔액 부족 — 구매 · 이벤트도 없다
        Assert.True((await f.Ledger.ApplyAsync(Buy("o1", 10))).Value!.Replayed);   // 다시 온 작업 — 다시 넣지 않는다

        Assert.Equal(1, await f.QueryAsync(db => db.Set<Purchase>().CountAsync()));
        var names = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().OrderBy(m => m.CreatedAtUtc).Select(m => m.EventName).ToListAsync());
        Assert.Equal(2, names.Count(n => n == "neo.economy.operation_applied"));   // 지급 + 구매
        Assert.Equal(1, names.Count(n => n == nameof(ItemBought)));
    }

    [Fact]
    public async Task Database_check_rejects_negative_balance_written_around_the_ledger()
    {
        await using var f = await EconomyFixture.CreateAsync();
        await f.Ledger.ApplyAsync(Op("u1", "grant", "g", AssetChange.Currency("gold", 5), AssetChange.Currency("gem", 3)));

        // 원장 검사를 비켜 간 쓰기 — AlsoSave 가 다른 자산 잔액을 음수로 만든다 → DB CHECK 제약 → 잔액 부족 오류, 아무것도 저장되지 않는다
        var result = await f.Ledger.ApplyAsync(new LedgerOperation("u1", "shop.purchase", "o1", [AssetChange.Currency("gold", -1)])
        {
            AlsoSave = async (db, ct) =>
            {
                var gem = await db.Set<NeoAssetBalance>().SingleAsync(b => b.OwnerId == "u1" && b.Code == "gem", ct);
                gem.Amount -= 10;
            },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, result.Error.Code);
        Assert.Equal("gem", result.Error.Extensions![EconomyProblemFields.Code]);
        Assert.Equal(3L, result.Error.Extensions[EconomyProblemFields.Available]);
        Assert.Equal(10L, result.Error.Extensions[EconomyProblemFields.Required]);
        Assert.Equal(5, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
        Assert.Equal(3, await f.Ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gem"));
        Assert.Equal(1, await f.QueryAsync(db => db.Set<NeoLedgerOperation>().CountAsync()));

        // 직접 쓴 음수 잔액도 DB 가 막는다
        var direct = await Assert.ThrowsAsync<DbUpdateException>(() => f.QueryAsync(async db =>
        {
            db.Add(new NeoAssetBalance { OwnerId = "u2", Kind = AssetKinds.Currency, Code = "gold", Amount = -1, Version = 1 });
            return await db.SaveChangesAsync();
        }));
        Assert.True(EfStore.IsCheckViolation(direct));
    }
}

public sealed class OutboxTests
{
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>FailuresLeft 만큼 실패한 뒤 받은 이벤트를 모은다.</summary>
    private sealed class RecordingBus : IEventBus
    {
        public ConcurrentBag<IIntegrationEvent> Published { get; } = [];

        public int FailuresLeft;

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
        {
            Assert.Equal(typeof(TEvent), integrationEvent.GetType());   // 실제 형식으로 보낸다
            if (Interlocked.Decrement(ref FailuresLeft) >= 0) throw new InvalidOperationException("broker down");
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private static async Task<(EconomyFixture Fixture, RecordingBus Bus, ManualClock Clock)> CreateAsync(Action<OutboxOptions>? configure = null)
    {
        var bus = new RecordingBus();
        var clock = new ManualClock();
        var f = await EconomyFixture.CreateAsync(outbox: configure, services: s =>
        {
            s.AddSingleton<IEventBus>(bus);
            s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
        });
        return (f, bus, clock);
    }

    private static async Task AddAsync(EconomyFixture f, ManualClock clock, params IIntegrationEvent[] events)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EconomyTestDbContext>();
        foreach (var e in events) db.AddOutboxEvent(e, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Publishes_saved_events_once()
    {
        var (f, bus, clock) = await CreateAsync();
        await using var _ = f;
        var bought = new ItemBought { OwnerId = "u1", Item = "sword" };
        await AddAsync(f, clock, bought, new ItemBought { OwnerId = "u2", Item = "shield" });

        var processor = f.Services.GetRequiredService<IOutboxProcessor>();
        Assert.Equal(2, await processor.ProcessOnceAsync());
        Assert.Equal(0, await processor.ProcessOnceAsync());

        var received = Assert.IsType<ItemBought>(bus.Published.Single(e => e.EventId == bought.EventId));
        Assert.Equal(bought, received);   // JSON 왕복 뒤 같은 값 (EventId · OccurredAtUtc 포함)
        var row = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync(m => m.Id == bought.EventId));
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.ProcessedAtUtc);
        Assert.Null(row.LockedUntilUtc);
    }

    [Fact]
    public async Task Failed_publish_is_retried_with_backoff_then_given_up()
    {
        var (f, bus, clock) = await CreateAsync(o =>
        {
            o.MaxAttempts = 4;
            o.RetryBaseDelay = TimeSpan.FromSeconds(2);
            o.RetryMaxDelay = TimeSpan.FromSeconds(5);
        });
        await using var _ = f;
        var processor = f.Services.GetRequiredService<IOutboxProcessor>();
        var e = new ItemBought { OwnerId = "u1", Item = "sword" };
        await AddAsync(f, clock, e);
        bus.FailuresLeft = 2;

        Assert.Equal(0, await processor.ProcessOnceAsync());   // 1회 실패 → 2초 뒤
        var row = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync());
        Assert.Equal(1, row.Attempts);
        Assert.Contains("broker down", row.LastError);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddSeconds(2), row.NextAttemptAtUtc);

        Assert.Equal(0, await processor.ProcessOnceAsync());   // 아직 때가 아니다
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, await processor.ProcessOnceAsync());   // 2회 실패 → 4초 뒤
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddSeconds(4), (await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync())).NextAttemptAtUtc);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(1, await processor.ProcessOnceAsync());   // 3회째 성공
        Assert.Single(bus.Published);
        row = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync());
        Assert.Equal(3, row.Attempts);
        Assert.NotNull(row.ProcessedAtUtc);
        Assert.Null(row.LastError);

        // 계속 실패하면 MaxAttempts 에서 포기 (대기는 RetryMaxDelay 까지)
        var doomed = new ItemBought { OwnerId = "u1", Item = "bow" };
        await AddAsync(f, clock, doomed);
        bus.FailuresLeft = 100;
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, await processor.ProcessOnceAsync());
            clock.Advance(TimeSpan.FromSeconds(5));
        }
        row = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync(m => m.Id == doomed.EventId));
        Assert.Equal(4, row.Attempts);
        Assert.NotNull(row.FailedAtUtc);
        Assert.Null(row.ProcessedAtUtc);
        clock.Advance(TimeSpan.FromMinutes(10));
        bus.FailuresLeft = 0;
        Assert.Equal(0, await processor.ProcessOnceAsync());   // 포기한 줄은 다시 보내지 않는다
    }

    [Fact]
    public async Task Unknown_event_type_is_given_up_immediately()
    {
        var (f, _, clock) = await CreateAsync();
        await using var __ = f;
        await AddAsync(f, clock, new ItemBought());
        await f.QueryAsync(db => db.Set<NeoOutboxMessage>().ExecuteUpdateAsync(s => s.SetProperty(m => m.EventType, "Nope.Missing, Nope")));

        Assert.Equal(0, await f.Services.GetRequiredService<IOutboxProcessor>().ProcessOnceAsync());
        var row = await f.QueryAsync(db => db.Set<NeoOutboxMessage>().SingleAsync());
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.FailedAtUtc);
    }

    [Fact]
    public async Task Concurrent_publishers_send_each_event_once()
    {
        var (f, bus, clock) = await CreateAsync(o => o.BatchSize = 10);
        await using var _ = f;
        var events = Enumerable.Range(0, 60).Select(i => new ItemBought { OwnerId = "u" + i, Item = "x" }).ToArray();
        await AddAsync(f, clock, events);

        // 서버 세 대의 발행기 (각자 다른 인스턴스) 가 동시에 돈다
        var processors = Enumerable.Range(0, 3).Select(_ => ActivatorUtilities.CreateInstance<OutboxProcessor<EconomyTestDbContext>>(f.Services)).ToArray();
        var total = 0;
        while (true)
        {
            var round = await Task.WhenAll(processors.Select(p => Task.Run(() => p.ProcessOnceAsync())));
            if (round.Sum() == 0) break;
            total += round.Sum();
        }

        Assert.Equal(60, total);
        Assert.Equal(60, bus.Published.Count);
        Assert.Equal(events.Select(e => e.EventId).Order(), bus.Published.Select(e => e.EventId).Order());
    }

    [Fact]
    public async Task Expired_lock_is_taken_over_and_old_processed_rows_are_removed()
    {
        var (f, bus, clock) = await CreateAsync(o =>
        {
            o.LockTimeout = TimeSpan.FromMinutes(1);
            o.RetainProcessed = TimeSpan.FromDays(1);
        });
        await using var _ = f;
        var e = new ItemBought { OwnerId = "u1" };
        await AddAsync(f, clock, e);
        // 다른 발행기가 잡고 죽었다
        var now = clock.GetUtcNow().UtcDateTime;
        await f.QueryAsync(db => db.Set<NeoOutboxMessage>().ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntilUtc, now.AddMinutes(1)).SetProperty(m => m.LockedBy, "dead")));

        var processor = f.Services.GetRequiredService<IOutboxProcessor>();
        Assert.Equal(0, await processor.ProcessOnceAsync());
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await processor.ProcessOnceAsync());
        Assert.Single(bus.Published);

        clock.Advance(TimeSpan.FromDays(2));
        await processor.ProcessOnceAsync();
        Assert.Equal(0, await f.QueryAsync(db => db.Set<NeoOutboxMessage>().CountAsync()));
    }

    [Fact]
    public void Add_requires_outbox_model()
    {
        using var db = new NoOutboxContext();
        var ex = Assert.Throws<InvalidOperationException>(() => db.AddOutboxEvent(new ItemBought()));
        Assert.Contains("AddNeoOutbox", ex.Message);
    }

    private sealed class NoOutboxContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlite("Data Source=:memory:");
    }
}

/// <summary>원장 API (MapNeoEconomyEndpoints).</summary>
public sealed class EconomyEndpointTests
{
    [Fact]
    public async Task Me_and_admin_endpoints()
    {
        var path = Path.Combine(Path.GetTempPath(), $"neo-economy-api-{Guid.NewGuid():N}.db");
        var connection = EconomyFixture.Connection(path);
        var host = await ProtectedHost.StartAsync(services: s =>
        {
            s.AddNeoDbContext<EconomyTestDbContext>((_, o) => o.UseSqlite(connection));
            s.AddNeoEconomy<EconomyTestDbContext>();
        }, map: app => app.MapNeoEconomyEndpoints());
        await using (var scope = host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<EconomyTestDbContext>().Database.EnsureCreatedAsync();

        HttpRequestMessage Admin(HttpMethod method, string route, object? body = null)
        {
            var request = ProtectedHost.Request(method, route, "admin-1", body: body);
            request.Headers.Add("X-Test-Roles", "Admin");
            return request;
        }

        var grant = new LedgerOperationRequest { Reason = "admin.compensation", ReferenceId = "ticket-7", Changes = [AssetChange.Currency("gold", 50)] };
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, EconomyRoutes.ForUser(EconomyRoutes.UserOperations, "u1"), "u1", body: grant))).StatusCode);
        var applied = await host.Client.SendAsync(Admin(HttpMethod.Post, EconomyRoutes.ForUser(EconomyRoutes.UserOperations, "u1"), grant));
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var receipt = (await applied.Content.ReadFromJsonAsync<LedgerReceiptDto>())!;
        Assert.False(receipt.Replayed);
        Assert.True((await (await host.Client.SendAsync(Admin(HttpMethod.Post, EconomyRoutes.ForUser(EconomyRoutes.UserOperations, "u1"), grant))).Content.ReadFromJsonAsync<LedgerReceiptDto>())!.Replayed);

        var take = new LedgerOperationRequest { Reason = "admin.correction", ReferenceId = "ticket-8", Changes = [AssetChange.Currency("gold", -80)] };
        var short_ = await host.Client.SendAsync(Admin(HttpMethod.Post, EconomyRoutes.ForUser(EconomyRoutes.UserOperations, "u1"), take));
        Assert.Equal(HttpStatusCode.Conflict, short_.StatusCode);
        var problem = await short_.ReadProblemAsync();
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, problem.Code());
        Assert.Equal(80, problem.GetProperty(EconomyProblemFields.Required).GetInt64());
        Assert.Equal(50, problem.GetProperty(EconomyProblemFields.Available).GetInt64());

        var invalid = await host.Client.SendAsync(Admin(HttpMethod.Post, EconomyRoutes.ForUser(EconomyRoutes.UserOperations, "u1"), new LedgerOperationRequest { Reason = "x", ReferenceId = "y" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, EconomyRoutes.MyWallet))).StatusCode);
        var wallet = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, EconomyRoutes.MyWallet, "u1"));
        Assert.Equal(50, (await wallet.Content.ReadFromJsonAsync<WalletDto>())!.Currencies.Single().Amount);
        var ledger = (await (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, EconomyRoutes.LedgerPage(EconomyRoutes.MyLedger, null, 10), "u1"))).Content.ReadFromJsonAsync<LedgerPageDto>())!;
        var entry = Assert.Single(ledger.Entries);
        Assert.Equal("ticket-7", entry.ReferenceId);
        Assert.Equal(receipt.OperationId, entry.OperationId);
        Assert.Empty((await (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, EconomyRoutes.MyWallet, "u2"))).Content.ReadFromJsonAsync<WalletDto>())!.Currencies);

        var admin = await host.Client.SendAsync(Admin(HttpMethod.Get, EconomyRoutes.ForUser(EconomyRoutes.UserLedger, "u1")));
        Assert.Single((await admin.Content.ReadFromJsonAsync<LedgerPageDto>())!.Entries);
        await host.DisposeAsync();
        File.Delete(path);
    }
}
