using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Neo.AdventureWorks.Domain;
using Neo.Data.EntityFramework;

namespace Neo.AdventureWorks.Infrastructure.Persistence;

/// <summary>
/// 이미 있는 AdventureWorks2017 의 일부 테이블만 매핑한다. 쓰지 않는 열(rowguid, ProductModelID 등)은 매핑하지 않는다 —
/// DB 기본값이 있거나 NULL 을 허용하므로 등록이 그대로 된다.
/// </summary>
public sealed class AdventureWorksDbContext : NeoDbContext
{
    public AdventureWorksDbContext(DbContextOptions<AdventureWorksDbContext> options) : base(options)
    {
    }

    public DbSet<Product> Products => Set<Product>();
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("Product", "Production");
        b.Property(p => p.Id).HasColumnName("ProductID");
        b.Property(p => p.Name).IsRequired().HasMaxLength(Product.NameMaxLength);
        b.Property(p => p.ProductNumber).IsRequired().HasMaxLength(Product.NumberMaxLength);
        b.Property(p => p.ProductSubcategoryId).HasColumnName("ProductSubcategoryID");
        b.Property(p => p.Color).HasMaxLength(Product.ColorMaxLength);
        b.Property(p => p.Size).HasMaxLength(Product.SizeMaxLength);
        b.Property(p => p.StandardCost).HasColumnType("money");
        b.Property(p => p.ListPrice).HasColumnType("money");
        b.Property(p => p.SellStartDate).HasColumnType("datetime");
        b.Property(p => p.SellEndDate).HasColumnType("datetime");
        b.Property(p => p.ModifiedDate).HasColumnType("datetime");
        b.HasOne<ProductSubcategory>().WithMany().HasForeignKey(p => p.ProductSubcategoryId);
    }
}

internal sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> b)
    {
        b.ToTable("ProductCategory", "Production");
        b.Property(c => c.Id).HasColumnName("ProductCategoryID");
        b.Property(c => c.Name).HasMaxLength(50);
    }
}

internal sealed class ProductSubcategoryConfiguration : IEntityTypeConfiguration<ProductSubcategory>
{
    public void Configure(EntityTypeBuilder<ProductSubcategory> b)
    {
        b.ToTable("ProductSubcategory", "Production");
        b.Property(s => s.Id).HasColumnName("ProductSubcategoryID");
        b.Property(s => s.CategoryId).HasColumnName("ProductCategoryID");
        b.Property(s => s.Name).HasMaxLength(50);
        b.HasOne<ProductCategory>().WithMany().HasForeignKey(s => s.CategoryId);
    }
}
