using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Business.Events;
using Neo.Core.Paging;
using Neo.Core.Specifications;
using Neo.Data.EntityFramework;
using Neo.Data.Files;
using Neo.Data.Files.Serialization;
using Neo.Data.InMemory;
using Neo.Data.Repositories;
using Neo.Data.Sql;
using Neo.Testing;

namespace Neo.Framework.Tests;

public sealed class TestDbContext : NeoDbContext
{
    public TestDbContext(DbContextOptions<TestDbContext> options) : base(options)
    {
    }

    public DbSet<Item> Items => Set<Item>();
}

public sealed class ItemCreatedRecorder : IDomainEventHandler<ItemCreated>
{
    public static readonly List<Guid> Received = new();

    public Task HandleAsync(ItemCreated domainEvent, CancellationToken cancellationToken)
    {
        lock (Received) Received.Add(domainEvent.ItemId);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 같은 계약(IRepository)을 모든 저장소 구현에 대해 동일하게 검증한다.
/// 새 저장소 구현을 추가하면 여기 Provider 를 하나 추가하면 된다.
/// </summary>
public class RepositoryTests
{
    private static ServiceProvider Build(string provider, FakeClock clock)
        => TestServices.Build(services =>
        {
            services.AddNeoBusiness(typeof(RepositoryTests).Assembly);
            switch (provider)
            {
                case "sqlite":
                    services.AddNeoSqliteMemory<TestDbContext>("test-" + Guid.NewGuid().ToString("N"));
                    break;
                case "memory":
                    services.AddNeoInMemoryStore();
                    break;
                case "json":
                    services.AddNeoFileDatabase(o => o.RootPath = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N")));
                    break;
            }
        }, clock);

    [Theory]
    [InlineData("sqlite")]
    [InlineData("memory")]
    [InlineData("json")]
    public async Task Crud_auditing_soft_delete_and_paging(string provider)
    {
        var clock = new FakeClock();
        await using var sp = Build(provider, clock);
        if (provider == "sqlite") await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);

        Guid firstId;
        await using (var scope = sp.CreateAsyncScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var first = Item.Create("A", 100);
            firstId = first.Id;
            await repo.AddAsync(first);
            for (var i = 0; i < 4; i++) await repo.AddAsync(Item.Create("B" + i, i));
            await uow.SaveChangesAsync();

            Assert.Equal(clock.UtcNow, first.CreatedAtUtc);
            Assert.Equal("test-user", first.CreatedBy);
        }

        clock.Advance(TimeSpan.FromHours(1));

        await using (var scope = sp.CreateAsyncScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var item = await repo.GetByIdAsync(firstId);
            Assert.NotNull(item);
            item!.Rename("A2");
            await repo.UpdateAsync(item);
            await uow.SaveChangesAsync();
            Assert.Equal(clock.UtcNow, item.UpdatedAtUtc);

            var page = await repo.PageAsync(new PageRequest(1, 2), new WhereSpecification<Item>(x => x.Name.StartsWith("B")));
            Assert.Equal(4, page.TotalCount);
            Assert.Equal(2, page.Items.Count);
            Assert.Equal(2, page.TotalPages);

            await repo.RemoveAsync(item);
            await uow.SaveChangesAsync();
        }

        await using (var scope = sp.CreateAsyncScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
            Assert.Null(await repo.GetByIdAsync(firstId));   // 소프트 삭제되어 조회되지 않음
            Assert.Equal(4, await repo.CountAsync());
        }
    }

    [Fact]
    public async Task Ef_dispatches_domain_events_after_save()
    {
        await using var sp = Build("sqlite", new FakeClock());
        await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);

        await using var scope = sp.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
        var item = Item.Create("evt", 1);
        await repo.AddAsync(item);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        lock (ItemCreatedRecorder.Received) Assert.Contains(item.Id, ItemCreatedRecorder.Received);
        Assert.Empty(item.DomainEvents);
    }

    [Fact]
    public async Task Dapper_executor_shares_sqlite_memory_database_with_ef()
    {
        await using var sp = Build("sqlite", new FakeClock());
        await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);

        await using var scope = sp.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>().AddAsync(Item.Create("sql", 7));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        var sql = scope.ServiceProvider.GetRequiredService<ISqlExecutor>();
        var names = await sql.QueryAsync<string>("SELECT Name FROM Items WHERE IsDeleted = 0");
        Assert.Contains("sql", names);
    }

    [Fact]
    public async Task InMemory_assigns_integer_keys()
    {
        await using var sp = Build("memory", new FakeClock());
        await using var scope = sp.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<Counter, int>>();

        var a = new Counter { Label = "a" };
        var b = new Counter { Label = "b" };
        await repo.AddAsync(a);
        await repo.AddAsync(b);

        Assert.Equal(1, a.Id);
        Assert.Equal(2, b.Id);
    }

    [Fact]
    public async Task Json_file_repository_persists_across_instances()
    {
        var root = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"));

        ServiceProvider Create() => TestServices.Build(s => s.AddNeoFileDatabase(o => o.RootPath = root));

        Guid id;
        await using (var sp = Create())
        await using (var scope = sp.CreateAsyncScope())
        {
            var item = Item.Create("파일", 10);
            id = item.Id;
            await scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>().AddAsync(item);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        Assert.True(File.Exists(Path.Combine(root, "Item.json")));

        await using (var sp = Create())
        await using (var scope = sp.CreateAsyncScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>().GetByIdAsync(id);
            Assert.Equal("파일", loaded?.Name);
        }
    }

    [Fact]
    public async Task Xml_file_repository_persists_poco()
    {
        var root = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"));
        await using (var sp = TestServices.Build(s => s.AddNeoFileDatabase(o => { o.RootPath = root; o.Format = DataFormat.Xml; })))
        await using (var scope = sp.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRepository<Setting, string>>().AddAsync(new Setting { Id = "lang", Value = "ko" });
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        var xml = await File.ReadAllTextAsync(Path.Combine(root, "Setting.xml"));
        Assert.Contains("<Value>ko</Value>", xml);
    }
}
