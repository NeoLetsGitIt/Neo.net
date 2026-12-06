using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Neo.Data.EntityFramework;
using Neo.WideWorldImporters.Domain;

namespace Neo.WideWorldImporters.Infrastructure.Persistence;

/// <summary>
/// 이미 있는 WideWorldImporters 의 일부 테이블만 매핑한다.
/// Warehouse.StockItems 는 시스템 버전 관리 테이블이다 — ValidFrom/ValidTo 는 DB 가 채우고, 계산 열(Tags, SearchDetails)과
/// 쓰지 않는 열(Photo, CustomFields 등)은 매핑하지 않는다. 키는 시퀀스(Sequences.StockItemID) 기본값으로 DB 가 정한다.
/// </summary>
public sealed class WideWorldImportersDbContext : NeoDbContext
{
    public WideWorldImportersDbContext(DbContextOptions<WideWorldImportersDbContext> options) : base(options)
    {
    }

    public DbSet<StockItem> StockItems => Set<StockItem>();
}

internal sealed class StockItemConfiguration : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> b)
    {
        b.ToTable("StockItems", "Warehouse", t => t.IsTemporal(x =>
        {
            x.HasPeriodStart("ValidFrom");
            x.HasPeriodEnd("ValidTo");
            x.UseHistoryTable("StockItems_Archive", "Warehouse");
        }));
        b.Property(s => s.Id).HasColumnName("StockItemID").HasDefaultValueSql("NEXT VALUE FOR [Sequences].[StockItemID]");
        b.Property(s => s.Name).HasColumnName("StockItemName").IsRequired().HasMaxLength(StockItem.NameMaxLength);
        b.Property(s => s.SupplierId).HasColumnName("SupplierID");
        b.Property(s => s.ColorId).HasColumnName("ColorID");
        b.Property(s => s.UnitPackageId).HasColumnName("UnitPackageID");
        b.Property(s => s.OuterPackageId).HasColumnName("OuterPackageID");
        b.Property(s => s.Brand).HasMaxLength(StockItem.BrandMaxLength);
        b.Property(s => s.Size).HasMaxLength(StockItem.SizeMaxLength);
        b.Property(s => s.TaxRate).HasPrecision(18, 3);
        b.Property(s => s.UnitPrice).HasPrecision(18, 2);
        b.Property(s => s.RecommendedRetailPrice).HasPrecision(18, 2);
        b.Property(s => s.TypicalWeightPerUnit).HasPrecision(18, 3);
        b.HasOne<Supplier>().WithMany().HasForeignKey(s => s.SupplierId);
        b.HasOne<Color>().WithMany().HasForeignKey(s => s.ColorId);
    }
}

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("Suppliers", "Purchasing", t => t.IsTemporal(x =>
        {
            x.HasPeriodStart("ValidFrom");
            x.HasPeriodEnd("ValidTo");
            x.UseHistoryTable("Suppliers_Archive", "Purchasing");
        }));
        b.Property(s => s.Id).HasColumnName("SupplierID");
        b.Property(s => s.Name).HasColumnName("SupplierName").HasMaxLength(100);
    }
}

internal sealed class ColorConfiguration : IEntityTypeConfiguration<Color>
{
    public void Configure(EntityTypeBuilder<Color> b)
    {
        b.ToTable("Colors", "Warehouse", t => t.IsTemporal(x =>
        {
            x.HasPeriodStart("ValidFrom");
            x.HasPeriodEnd("ValidTo");
            x.UseHistoryTable("Colors_Archive", "Warehouse");
        }));
        b.Property(c => c.Id).HasColumnName("ColorID");
        b.Property(c => c.Name).HasColumnName("ColorName").HasMaxLength(20);
    }
}
