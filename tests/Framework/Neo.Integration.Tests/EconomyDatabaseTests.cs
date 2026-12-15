using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.SqlServer;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Economy.Outbox;
using Neo.Infrastructure.Messaging;
using Neo.Testing;
using Npgsql;

namespace Neo.Integration.Tests;

public sealed class EconomyItDbContext(DbContextOptions<EconomyItDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddNeoEconomy();
        modelBuilder.AddNeoOutbox();
    }
}

public sealed record ItLedgerEvent : IntegrationEvent
{
    public int N { get; init; }
}

/// <summary>
/// 실제 DB 엔진 4종에서 원장의 동시 차감 · 동시 첫 지급 · 같은 요청 중복과 아웃박스 동시 발행을 확인한다
/// (낙관적 동시성 · 키 충돌 오류 번호가 엔진마다 다르다). 테스트마다 새 데이터베이스를 만들고 지운다.
/// </summary>
public class EconomyDatabaseTests
{
    [IntegrationFact("NEO_IT_SQLSERVER")]
    public Task SqlServer() => RunAsync(s => s.AddNeoSqlServer<EconomyItDbContext>(
        new SqlConnectionStringBuilder(Env.Get("NEO_IT_SQLSERVER")) { InitialCatalog = Env.Unique("neo_eco_") }.ConnectionString));

    [IntegrationFact("NEO_IT_MARIADB")]
    public Task MariaDb() => RunAsync(s => s.AddNeoMariaDb<EconomyItDbContext>(
        new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MARIADB")) { Database = Env.Unique("neo_eco_") }.ConnectionString, "11.4"));

    [IntegrationFact("NEO_IT_POSTGRES")]
    public Task PostgreSql() => RunAsync(s => s.AddNeoPostgreSql<EconomyItDbContext>(
        new NpgsqlConnectionStringBuilder(Env.Get("NEO_IT_POSTGRES")) { Database = Env.Unique("neo_eco_") }.ConnectionString));

    [IntegrationFact("NEO_IT_MYSQL")]
    public Task MySql() => RunAsync(s => s.AddNeoMySql<EconomyItDbContext>(
        new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MYSQL")) { Database = Env.Unique("neo_eco_") }.ConnectionString, "8.4"));

    private sealed class CountingBus : IEventBus
    {
        public ConcurrentBag<Guid> Ids { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
        {
            Ids.Add(integrationEvent.EventId);
            return Task.CompletedTask;
        }
    }

    private static async Task RunAsync(Action<IServiceCollection> provider)
    {
        var bus = new CountingBus();
        await using var sp = TestServices.Build(s =>
        {
            provider(s);
            s.AddNeoEconomy<EconomyItDbContext>(configure: o => o.MaxConcurrencyRetries = 200);
            s.AddNeoOutbox<EconomyItDbContext>(configure: o =>
            {
                o.RunPublisher = false;
                o.BatchSize = 10;
            });
            s.AddSingleton<IEventBus>(bus);
        });
        await sp.InitializeNeoDatabaseAsync<EconomyItDbContext>(DatabaseInitializeMode.EnsureCreated);
        try
        {
            var ledger = sp.GetRequiredService<ILedgerService>();

            // 동시 첫 지급 (잔액 행이 없다) — 모두 반영
            var grants = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(()
                => ledger.ApplyAsync(new LedgerOperation("u1", "grant", "g" + i, [AssetChange.Currency("gold", 10)])))));
            Assert.All(grants, r => Assert.True(r.IsSuccess, r.Error.Code));
            Assert.Equal(100, await ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));

            // 동시 차감 — 정확히 잔액만큼만
            var spends = await Task.WhenAll(Enumerable.Range(0, 25).Select(i => Task.Run(()
                => ledger.ApplyAsync(new LedgerOperation("u1", "spend", "s" + i, [AssetChange.Currency("gold", -10), AssetChange.Item("arrow", 1)])))));
            Assert.Equal(10, spends.Count(r => r.IsSuccess));
            Assert.All(spends.Where(r => !r.IsSuccess), r => Assert.Equal(EconomyErrorCodes.InsufficientBalance, r.Error.Code));
            Assert.Equal(0, await ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gold"));
            Assert.Equal(10, await ledger.GetBalanceAsync("u1", AssetKinds.Item, "arrow"));

            // 같은 요청 동시에 — 한 번만
            var same = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(()
                => ledger.ApplyAsync(new LedgerOperation("u1", "iap", "txn-1", [AssetChange.Currency("gem", 7)])))));
            Assert.All(same, r => Assert.True(r.IsSuccess, r.Error.Code));
            Assert.Single(same, r => !r.Value!.Replayed);
            Assert.Equal(7, await ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gem"));

            // 잔액 0 이상 CHECK 제약 (엔진마다 열 이름 감싸기 · 오류 번호가 다르다) — 원장 검사를 비켜 간 음수는 잔액 부족 오류로
            var around = await ledger.ApplyAsync(new LedgerOperation("u1", "shop", "check-1", [AssetChange.Currency("gem", -1)])
            {
                AlsoSave = async (db, ct) => (await db.Set<NeoAssetBalance>().SingleAsync(b => b.OwnerId == "u1" && b.Kind == AssetKinds.Item && b.Code == "arrow", ct)).Amount -= 11,
            });
            Assert.Equal(EconomyErrorCodes.InsufficientBalance, around.Error.Code);
            Assert.Equal("arrow", around.Error.Extensions![EconomyProblemFields.Code]);
            Assert.Equal(7, await ledger.GetBalanceAsync("u1", AssetKinds.Currency, "gem"));
            Assert.Equal(10, await ledger.GetBalanceAsync("u1", AssetKinds.Item, "arrow"));
            await using (var scope = sp.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EconomyItDbContext>();
                db.Add(new NeoAssetBalance { OwnerId = "u2", Kind = AssetKinds.Currency, Code = "gold", Amount = -1, Version = 1 });
                var direct = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.True(EfStore.IsCheckViolation(direct), direct.InnerException?.Message);
            }

            // 아웃박스: 발행기 3개가 동시에 — 한 번씩
            await using (var scope = sp.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EconomyItDbContext>();
                for (var i = 0; i < 30; i++) db.AddOutboxEvent(new ItLedgerEvent { N = i });
                await db.SaveChangesAsync();
            }
            var processors = Enumerable.Range(0, 3).Select(_ => (IOutboxProcessor)ActivatorUtilities.CreateInstance<OutboxProcessor<EconomyItDbContext>>(sp)).ToArray();
            while ((await Task.WhenAll(processors.Select(p => Task.Run(() => p.ProcessOnceAsync())))).Sum() > 0)
            {
            }
            Assert.Equal(30, bus.Ids.Count);
            Assert.Equal(30, bus.Ids.Distinct().Count());
        }
        finally
        {
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<EconomyItDbContext>().Database.EnsureDeletedAsync();
        }
    }
}
