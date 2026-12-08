using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Storefront.Api.Data;

/// <summary>
/// The database session. Inheriting IdentityDbContext adds the AspNetUsers, AspNetRoles, AspNetUserRolesâ€¦
/// tables for accounts next to the store's own tables.
/// </summary>
public class StoreDbContext(DbContextOptions<StoreDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<InventoryLevel> InventoryLevels => Set<InventoryLevel>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Identity configures its own tables here; skipping this call breaks them
        base.OnModelCreating(b);

        b.Entity<AppUser>(e => e.Property(u => u.DisplayName).HasMaxLength(100));

        // the two roles exist in every database; fixed ids so the migration is stable
        b.Entity<IdentityRole>().HasData(
            new IdentityRole { Id = "8d3c5b1e-6f0a-4c39-9a51-3f2f6b0c7a01", Name = AppRoles.Customer, NormalizedName = "CUSTOMER", ConcurrencyStamp = "customer" },
            new IdentityRole { Id = "2b7e9f44-1d6c-4e8a-b0f3-7c5a9d2e8b02", Name = AppRoles.Admin, NormalizedName = "ADMIN", ConcurrencyStamp = "admin" });

        b.Entity<RefreshToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64).IsFixedLength();
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.UserId);
            e.HasOne(t => t.User).WithMany(u => u.RefreshTokens).HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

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
            e.ToTable(t => t.HasCheckConstraint("CK_ProductVariants_Price", "[Price] >= 0"));
        });

        b.Entity<Warehouse>(e =>
        {
            e.Property(w => w.Code).HasMaxLength(20);
            e.Property(w => w.Name).HasMaxLength(100);
            e.HasIndex(w => w.Code).IsUnique();
            // a filtered unique index: only rows with IsFulfillment = 1 take part, so at most one can have it
            e.HasIndex(w => w.IsFulfillment).IsUnique().HasFilter("[IsFulfillment] = 1");
        });

        b.Entity<InventoryLevel>(e =>
        {
            // one row per variant per almacén
            e.HasIndex(i => new { i.WarehouseId, i.VariantId }).IsUnique();
            e.Property(i => i.RowVersion).IsRowVersion();
            e.Ignore(i => i.Available);
            e.HasOne(i => i.Warehouse).WithMany(w => w.Levels).HasForeignKey(i => i.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(i => i.Variant).WithMany(v => v.Inventory).HasForeignKey(i => i.VariantId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_InventoryLevels_OnHand", "[OnHand] >= 0");
                t.HasCheckConstraint("CK_InventoryLevels_Reserved", "[Reserved] >= 0 AND [Reserved] <= [OnHand]");
                t.HasCheckConstraint("CK_InventoryLevels_ReorderPoint", "[ReorderPoint] IS NULL OR [ReorderPoint] >= 0");
            });
        });

        b.Entity<StockMovement>(e =>
        {
            // stored as text ("Receipt"), so the table reads well and reordering the enum can't corrupt rows
            e.Property(m => m.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(m => m.Reason).HasMaxLength(200);
            e.Property(m => m.Reference).HasMaxLength(100);
            e.HasIndex(m => new { m.WarehouseId, m.CreatedAt });
            e.HasIndex(m => new { m.VariantId, m.CreatedAt });
            e.HasIndex(m => m.TransferId);
            // the ledger is history: an almacén, variant or user with movements can't be deleted
            e.HasOne(m => m.Warehouse).WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.Variant).WithMany().HasForeignKey(m => m.VariantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.CreatedBy).WithMany().HasForeignKey(m => m.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_StockMovements_OnHandAfter", "[OnHandAfter] >= 0"));
        });
    }
}
