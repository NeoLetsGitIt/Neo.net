using Microsoft.EntityFrameworkCore;
#if (useSample)
using Microsoft.EntityFrameworkCore.Metadata.Builders;
#endif
using Neo.Identity;
#if (useSample)
using Neo.Starter.Domain;
#endif

namespace Neo.Starter.Infrastructure.Persistence;

/// <summary>회원(AspNet* 테이블) + 서비스 데이터를 한 DB 에 둔다.</summary>
public sealed class StarterDbContext : NeoIdentityDbContext<NeoUser>
{
    public StarterDbContext(DbContextOptions<StarterDbContext> options) : base(options)
    {
    }
#if (useSample)

    public DbSet<Item> Items => Set<Item>();
#endif
}
#if (useSample)

internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> b)
    {
        b.ToTable("Items");
        b.Property(i => i.Name).IsRequired().HasMaxLength(Item.NameMaxLength);
        b.Property(i => i.Description).HasMaxLength(Item.DescriptionMaxLength);
        b.Property(i => i.CreatedBy).HasMaxLength(450);
        b.Property(i => i.UpdatedBy).HasMaxLength(450);
        b.Property(i => i.DeletedBy).HasMaxLength(450);
        b.HasIndex(i => i.Name);
    }
}
#endif

