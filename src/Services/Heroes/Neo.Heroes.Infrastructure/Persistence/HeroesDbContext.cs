using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Neo.Data.Outbox;
using Neo.Economy;
using Neo.Heroes.Domain;
using Neo.Identity;
using Neo.World.Auction;
using Neo.World.Characters;
using Neo.World.Guild;
using Neo.World.Mail;

namespace Neo.Heroes.Infrastructure.Persistence;

/// <summary>회원(AspNet* 테이블) + 히어로 데이터 + 재화 · 아이템 원장 + 아웃박스 + 월드 캐릭터 · 길드 · 우편 · 경매를 한 DB 에 둔다.</summary>
public sealed class HeroesDbContext : NeoIdentityDbContext<NeoUser>
{
    public HeroesDbContext(DbContextOptions<HeroesDbContext> options) : base(options)
    {
    }

    public DbSet<Hero> Heroes => Set<Hero>();

    public DbSet<Comic> Comics => Set<Comic>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddNeoEconomy();   // 재화 · 아이템 원장 (Neo.Economy)
        builder.AddNeoOutbox();    // 트랜잭션 아웃박스 — 원장 · 히어로 변경과 같은 저장으로 이벤트를 넣는다
        builder.AddNeoWorldCharacters();   // 월드 캐릭터 (Neo.World — MMORPG 게이트웨이 · 존 서버)
        builder.AddNeoWorldGuilds();       // 길드 · 길드원 (M9 — 금고 골드는 원장)
        builder.AddNeoWorldMail();         // 우편 (M10 — 첨부는 원장)
        builder.AddNeoWorldAuctions();     // 경매장 (M10 — 물건 · 입찰 골드는 원장)
    }
}

internal sealed class HeroConfiguration : IEntityTypeConfiguration<Hero>
{
    public void Configure(EntityTypeBuilder<Hero> b)
    {
        b.ToTable("Heroes");
        b.Property(h => h.HeroName).IsRequired().HasMaxLength(Hero.NameMaxLength);
        b.Property(h => h.FirstName).HasMaxLength(Hero.NameMaxLength);
        b.Property(h => h.LastName).HasMaxLength(Hero.NameMaxLength);
        b.Property(h => h.CreatedBy).HasMaxLength(450);
        b.Property(h => h.UpdatedBy).HasMaxLength(450);
        b.Property(h => h.DeletedBy).HasMaxLength(450);
        b.HasIndex(h => h.HeroName);
        b.HasOne<Comic>().WithMany().HasForeignKey(h => h.ComicId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ComicConfiguration : IEntityTypeConfiguration<Comic>
{
    public void Configure(EntityTypeBuilder<Comic> b)
    {
        b.ToTable("Comics");
        b.Property(c => c.Id).ValueGeneratedNever();
        b.Property(c => c.Name).IsRequired().HasMaxLength(Comic.NameMaxLength);
    }
}
