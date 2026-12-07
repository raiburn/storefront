using Microsoft.EntityFrameworkCore;

namespace Storefront.Api.Data;

public class StoreDbContext(DbContextOptions<StoreDbContext> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Category>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(100);
            e.Property(c => c.Slug).HasMaxLength(100);
            e.HasIndex(c => c.Slug).IsUnique();
        });

        b.Entity<Product>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(200);
            e.Property(p => p.Slug).HasMaxLength(200);
            e.Property(p => p.Description).HasMaxLength(4000);
            e.Property(p => p.ImageUrl).HasMaxLength(500);
            e.HasIndex(p => p.Slug).IsUnique();
            e.HasOne(p => p.Category).WithMany(c => c.Products).HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ProductVariant>(e =>
        {
            e.Property(v => v.Sku).HasMaxLength(64);
            e.Property(v => v.Name).HasMaxLength(100);
            e.Property(v => v.Price).HasPrecision(10, 2);
            e.HasIndex(v => v.Sku).IsUnique();
            e.HasOne(v => v.Product).WithMany(p => p.Variants).HasForeignKey(v => v.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("CK_ProductVariants_Stock", "[Stock] >= 0"));
            e.ToTable(t => t.HasCheckConstraint("CK_ProductVariants_Price", "[Price] >= 0"));
        });
    }
}
