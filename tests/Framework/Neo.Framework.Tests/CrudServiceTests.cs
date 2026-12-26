using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Business.Services;
using Neo.Core.Domain;
using Neo.Core.Exceptions;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Data.Files;
using Neo.Data.InMemory;
using Neo.Data.Repositories;
using Neo.Testing;

namespace Neo.Framework.Tests;

/// <summary>자식 컬렉션이 있는 애그리거트.</summary>
public sealed class Basket : AggregateRoot<int>
{
    private readonly List<BasketLine> _lines = new();

    public string Name { get; set; } = string.Empty;

    public IReadOnlyCollection<BasketLine> Lines => _lines;

    public void SetLines(params string[] names)
    {
        _lines.Clear();
        _lines.AddRange(names.Select(n => new BasketLine { Name = n }));
    }
}

public sealed class BasketLine
{
    public int Id { get; set; }

    public int BasketId { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>바구니를 지우지 못하게 붙드는 기록 (외래 키 Restrict).</summary>
public sealed class BasketNote
{
    public int Id { get; set; }

    public int BasketId { get; set; }
}

public sealed class CrudTestDbContext : NeoDbContext
{
    public CrudTestDbContext(DbContextOptions<CrudTestDbContext> options) : base(options)
    {
    }

    public DbSet<Basket> Baskets => Set<Basket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Basket>().HasMany(b => b.Lines).WithOne().HasForeignKey(l => l.BasketId);
        modelBuilder.Entity<Basket>().Navigation(b => b.Lines).AutoInclude();
        modelBuilder.Entity<Basket>().HasIndex(b => b.Name).IsUnique();
        modelBuilder.Entity<BasketNote>().HasOne<Basket>().WithMany().HasForeignKey(n => n.BasketId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class BasketService : CrudServiceBase<Basket, int, string, string, string>
{
    public BasketService(IAppServiceContext context, IRepository<Basket, int> repository) : base(context, repository)
    {
    }

    protected override string ToDto(Basket entity) => $"{entity.Name}:{string.Join(',', entity.Lines.Select(l => l.Name))}";

    protected override Basket CreateEntity(string input)
    {
        var basket = new Basket { Name = input };
        basket.SetLines(input + "-1", input + "-2");
        return basket;
    }

    protected override void UpdateEntity(Basket entity, string input)
    {
        entity.Name = input;
        entity.SetLines(input + "-line");
        if (input == "broken") throw new BusinessRuleException("규칙 위반", "basket.broken");
    }

    protected override Task<Result> BeforeUpdateAsync(Basket entity, string input, CancellationToken cancellationToken)
        => Task.FromResult(input == "rejected" ? Result.Failure(Error.Conflict("basket.rejected", "거절")) : Result.Success());
}

public class CrudServiceTests
{
    private static async Task<ServiceProvider> BuildAsync(string provider)
    {
        var sp = TestServices.Build(services =>
        {
            services.AddNeoBusiness(typeof(CrudServiceTests).Assembly);
            services.AddScoped<BasketService>();
            switch (provider)
            {
                case "sqlite":
                    services.AddNeoSqliteMemory<CrudTestDbContext>("crud-" + Guid.NewGuid().ToString("N"));
                    break;
                case "memory":
                    services.AddNeoInMemoryStore();
                    break;
                case "json":
                    services.AddNeoFileDatabase(o => o.RootPath = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N")));
                    break;
            }
        }, new FakeClock());
        if (provider == "sqlite") await sp.InitializeNeoDatabaseAsync<CrudTestDbContext>(Neo.Data.DatabaseInitializeMode.EnsureCreated);
        return sp;
    }

    /// <summary>DB 가 거절한 추가(이름 중복)와 삭제(외래 키)가 같은 스코프의 다음 저장에 다시 끼어들지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_create_or_delete_does_not_poison_a_later_save_in_the_same_scope(bool delete)
    {
        await using var sp = await BuildAsync("sqlite");
        await using (var scope = sp.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<BasketService>();
            Assert.True((await service.CreateAsync("first")).IsSuccess);
            var db = scope.ServiceProvider.GetRequiredService<CrudTestDbContext>();
            db.Add(new BasketNote { BasketId = 1 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Assert.True(await FailsAsync(async () => delete ? await service.DeleteAsync(1) : await service.CreateAsync("first")));

            Assert.Equal("second:second-1,second-2", (await service.CreateAsync("second")).Value);
            Assert.Equal("first:first-1,first-2", (await service.GetAsync(1)).Value);
        }

        await using (var scope = sp.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CrudTestDbContext>();
            Assert.Equal(["first", "second"], await db.Baskets.OrderBy(b => b.Name).Select(b => b.Name).ToListAsync());
            Assert.Equal(4, await db.Set<BasketLine>().CountAsync());
        }

        static async Task<bool> FailsAsync(Func<Task<Result>> action)
        {
            try
            {
                return (await action()).IsFailure;
            }
            catch (DbUpdateException)
            {
                return true;
            }
        }
    }

    [Theory]
    [InlineData("sqlite", "rejected")]
    [InlineData("sqlite", "broken")]
    [InlineData("memory", "rejected")]
    [InlineData("memory", "broken")]
    [InlineData("json", "rejected")]
    [InlineData("json", "broken")]
    public async Task Rejected_update_is_not_saved_by_a_later_save_in_the_same_scope(string provider, string input)
    {
        await using var sp = await BuildAsync(provider);
        await using (var scope = sp.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<BasketService>();
            Assert.True((await service.CreateAsync("first")).IsSuccess);

            var rejected = await service.UpdateAsync(1, input);
            Assert.True(rejected.IsFailure);
            Assert.Equal("basket." + input, rejected.Error.Code);

            Assert.Equal("first:first-1,first-2", (await service.GetAsync(1)).Value);
            Assert.True((await service.CreateAsync("second")).IsSuccess); // 같은 스코프의 다음 저장
        }

        await using (var scope = sp.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<BasketService>();
            Assert.Equal("first:first-1,first-2", (await service.GetAsync(1)).Value);

            Assert.Equal("changed:changed-line", (await service.UpdateAsync(1, "changed")).Value); // 정상 수정은 그대로 된다
        }

        await using (var scope = sp.CreateAsyncScope())
            Assert.Equal("changed:changed-line", (await scope.ServiceProvider.GetRequiredService<BasketService>().GetAsync(1)).Value);
    }
}
