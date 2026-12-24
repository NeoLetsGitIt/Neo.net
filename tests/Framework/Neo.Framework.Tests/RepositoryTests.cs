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

/// <summary>이벤트를 받아 같은 스코프의 저장소로 다시 저장하는 처리기 (이름이 Source 인 항목만).</summary>
public sealed class CopyOnCreated : IDomainEventHandler<ItemCreated>
{
    public const string Source = "copy-source";
    public const string Copy = "copy-result";
    private readonly IServiceProvider _services;

    public CopyOnCreated(IServiceProvider services) => _services = services;

    public async Task HandleAsync(ItemCreated domainEvent, CancellationToken cancellationToken)
    {
        if (_services.GetService<IRepository<Item, Guid>>() is not { } repo) return;
        if (await repo.GetByIdAsync(domainEvent.ItemId, cancellationToken) is not { Name: Source }) return;
        await repo.AddAsync(Item.Create(Copy, 1), cancellationToken);
        await _services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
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

    private sealed class ByCreated : Specification<Item>
    {
        public ByCreated(bool thenByName)
        {
            ApplyOrderBy(x => x.CreatedAtUtc);
            if (thenByName) ApplyThenByDescending(x => x.Name);
        }
    }

    [Theory]
    [InlineData("sqlite")]
    [InlineData("memory")]
    [InlineData("json")]
    public async Task Pages_neither_repeat_nor_skip_rows_with_equal_sort_values(string provider)
    {
        await using var sp = Build(provider, new FakeClock());   // 시각이 모두 같다
        if (provider == "sqlite") await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);
        await using var scope = sp.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
        for (var i = 0; i < 9; i++) await repo.AddAsync(Item.Create("N" + i, 1));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        async Task<List<Item>> AllAsync(ISpecification<Item>? spec)
        {
            var all = new List<Item>();
            for (var page = 1; page <= 5; page++) all.AddRange((await repo.PageAsync(new PageRequest(page, 2), spec)).Items);
            return all;
        }

        foreach (var spec in new ISpecification<Item>?[] { null, new ByCreated(thenByName: false) })
        {
            var items = await AllAsync(spec);
            Assert.Equal(9, items.Select(x => x.Id).Distinct().Count());
            if (provider != "sqlite") Assert.Equal(items.OrderBy(x => x.Id).Select(x => x.Id), items.Select(x => x.Id));   // 마지막 기준은 키 (SQLite 는 GUID 를 글자로 견준다)
        }

        Assert.Equal(Enumerable.Range(0, 9).Reverse().Select(i => "N" + i), (await AllAsync(new ByCreated(thenByName: true))).Select(x => x.Name));
    }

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

    [Theory]
    [InlineData("commit", true)]
    [InlineData("rollback", false)]
    [InlineData("dispose", false)]
    [InlineData("ef-commit", true)]
    [InlineData("ef-dispose", false)]
    public async Task Ef_dispatches_events_only_after_the_transaction_commits(string end, bool dispatched)
    {
        await using var sp = Build("sqlite", new FakeClock());
        await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);
        await using var scope = sp.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var item = Item.Create("tx", 1);

        async Task SaveAsync()
        {
            await repo.AddAsync(item);
            await uow.SaveChangesAsync();
            Assert.False(WasDispatched(item.Id)); // 커밋 전에는 나가지 않는다
        }

        if (end.StartsWith("ef-", StringComparison.Ordinal))
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await SaveAsync();
            if (end == "ef-commit") await transaction.CommitAsync();
        }
        else
        {
            await using var transaction = await uow.BeginTransactionAsync();
            await using (await uow.BeginTransactionAsync()) await SaveAsync(); // 안쪽 트랜잭션은 바깥에 참여한다
            if (end == "commit") await transaction.CommitAsync();
            if (end == "rollback") await transaction.RollbackAsync();
        }

        Assert.Equal(dispatched, WasDispatched(item.Id));

        // 이전 트랜잭션의 이벤트가 다음 저장에 섞이지 않는다
        var next = Item.Create("next", 1);
        await repo.AddAsync(next);
        await uow.SaveChangesAsync();
        Assert.True(WasDispatched(next.Id));
        Assert.Equal(dispatched, WasDispatched(item.Id));
    }

    [Fact]
    public async Task Event_handler_can_save_with_the_same_context_after_commit()
    {
        await using var sp = Build("sqlite", new FakeClock());
        await sp.InitializeNeoDatabaseAsync<TestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);
        await using var scope = sp.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<Item, Guid>>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await using (var transaction = await uow.BeginTransactionAsync())
        {
            await repo.AddAsync(Item.Create(CopyOnCreated.Source, 1));
            await uow.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        Assert.Equal(1, await repo.CountAsync(new WhereSpecification<Item>(x => x.Name == CopyOnCreated.Copy)));
    }

    private static bool WasDispatched(Guid id)
    {
        lock (ItemCreatedRecorder.Received) return ItemCreatedRecorder.Received.Contains(id);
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
