using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Neo.Heroes.Domain;
using Neo.Identity;

namespace Neo.Heroes.Infrastructure.Persistence;

/// <summary>회원(AspNet* 테이블) + 히어로 데이터를 한 DB 에 둔다.</summary>
public sealed class HeroesDbContext : NeoIdentityDbContext<NeoUser>
{
    public HeroesDbContext(DbContextOptions<HeroesDbContext> options) : base(options)
    {
    }

    public DbSet<Hero> Heroes => Set<Hero>();

    public DbSet<Comic> Comics => Set<Comic>();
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
