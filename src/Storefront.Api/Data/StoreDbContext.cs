using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Storefront.Api.Data;

/// <summary>
/// The database session. Inheriting IdentityDbContext adds the AspNetUsers, AspNetRoles, AspNetUserRoles…
/// tables for accounts next to the store's own tables.
/// </summary>
public class StoreDbContext(DbContextOptions<StoreDbContext> options) : IdentityDbContext<AppUser>(options)
{
    /// <summary>Most units of one variant a cart line can hold. The database enforces it too.</summary>
    public const int MaxCartQuantity = 10;

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<InventoryLevel> InventoryLevels => Set<InventoryLevel>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<OrderEvent> OrderEvents => Set<OrderEvent>();
    public DbSet<StripeEvent> StripeEvents => Set<StripeEvent>();
    public DbSet<UnmatchedPayment> UnmatchedPayments => Set<UnmatchedPayment>();

    /// <summary>Order numbers come from this sequence: unique and never reused, even if an insert rolls back.</summary>
    public const string OrderNumberSequence = "OrderNumbers";
    public const int FirstOrderNumber = 100001;
    /// <summary>Lowercase letters, digits and inner dashes: "canvas-work-jacket". Binary collation, so "A" isn't "a".</summary>
    private const string SlugCheck =
        "LEN([Slug]) > 0 AND [Slug] COLLATE Latin1_General_BIN NOT LIKE '%[^a-z0-9-]%' AND [Slug] NOT LIKE '-%' AND [Slug] NOT LIKE '%-'";
    public const int MaxCarrierLength = 50;
    public const int MaxTrackingNumberLength = 100;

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
            e.ToTable(t => t.HasCheckConstraint("CK_Categories_Slug", SlugCheck));
        });

        b.Entity<Product>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(200);
            e.Property(p => p.Slug).HasMaxLength(200);
            e.Property(p => p.Description).HasMaxLength(4000);
            e.Property(p => p.ImageUrl).HasMaxLength(500);
            e.HasIndex(p => p.Slug).IsUnique();
            e.Property(p => p.RowVersion).IsRowVersion();
            e.ToTable(t => t.HasCheckConstraint("CK_Products_Slug", SlugCheck));
            e.HasOne(p => p.Category).WithMany(c => c.Products).HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ProductVariant>(e =>
        {
            e.Property(v => v.Sku).HasMaxLength(64);
            e.Property(v => v.Name).HasMaxLength(100);
            e.Property(v => v.Price).HasPrecision(10, 2);
            e.HasIndex(v => v.Sku).IsUnique();
            e.HasOne(v => v.Product).WithMany(p => p.Variants).HasForeignKey(v => v.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.Property(v => v.RowVersion).IsRowVersion();
            // IsActive and CreatedAt get no database default here: a bool default of true would make EF skip
            // sending `false` (the CLR default). The AdminCatalog migration fills existing rows instead.
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_ProductVariants_Price", "[Price] >= 0");
                // a binary collation makes the range case-sensitive: the database's default collation would let "jkt-1" through
                t.HasCheckConstraint("CK_ProductVariants_Sku", "LEN([Sku]) > 0 AND [Sku] COLLATE Latin1_General_BIN NOT LIKE '%[^A-Z0-9-]%'");
            });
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
            // "every movement for order SF-100001"
            e.HasIndex(m => m.Reference);
            // the ledger is history: an almacén, variant or user with movements can't be deleted
            e.HasOne(m => m.Warehouse).WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.Variant).WithMany().HasForeignKey(m => m.VariantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(m => m.CreatedBy).WithMany().HasForeignKey(m => m.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_StockMovements_OnHandAfter", "[OnHandAfter] >= 0"));
        });

        b.Entity<Cart>(e =>
        {
            // ValueGeneratedNever: the app makes the Guid (it goes in the cookie), not SQL Server
            e.Property(c => c.Id).ValueGeneratedNever();
            // one cart per customer; guest carts (UserId null) don't take part
            e.HasIndex(c => c.UserId).IsUnique().HasFilter("[UserId] IS NOT NULL");
            e.HasIndex(c => c.UpdatedAt);
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CartItem>(e =>
        {
            // a composite primary key: the pair is the identity, so the same variant can't be on two lines
            e.HasKey(i => new { i.CartId, i.VariantId });
            e.Property(i => i.UnitPriceWhenAdded).HasPrecision(10, 2);
            e.HasOne(i => i.Cart).WithMany(c => c.Items).HasForeignKey(i => i.CartId).OnDelete(DeleteBehavior.Cascade);
            // carts aren't history (orders will be): deleting a variant just drops it from carts
            e.HasOne(i => i.Variant).WithMany().HasForeignKey(i => i.VariantId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("CK_CartItems_Quantity", $"[Quantity] BETWEEN 1 AND {MaxCartQuantity}"));
        });

        b.HasSequence<int>(OrderNumberSequence).StartsAt(FirstOrderNumber);

        b.Entity<Order>(e =>
        {
            // SQL Server fills the number on insert; EF reads it back in the same round trip
            e.Property(o => o.Number).HasMaxLength(20).HasDefaultValueSql($"CONCAT('SF-', NEXT VALUE FOR {OrderNumberSequence})");
            e.HasIndex(o => o.Number).IsUnique();
            e.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(o => o.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(o => o.Subtotal).HasPrecision(10, 2);
            e.Property(o => o.ShippingCost).HasPrecision(10, 2);
            e.Property(o => o.Total).HasPrecision(10, 2);
            e.Property(o => o.PaymentId).HasMaxLength(100);
            e.Property(o => o.RefundId).HasMaxLength(100);
            e.Property(o => o.RefundFailure).HasMaxLength(200);
            e.Property(o => o.DisputeId).HasMaxLength(100);
            e.Property(o => o.DisputeStatus).HasMaxLength(30);
            // webhooks find the order by Stripe's payment id; null for orders the fake gateway never charged
            e.HasIndex(o => o.PaymentId).IsUnique().HasFilter("[PaymentId] IS NOT NULL");
            e.Property(o => o.Carrier).HasMaxLength(MaxCarrierLength);
            e.Property(o => o.TrackingNumber).HasMaxLength(MaxTrackingNumberLength);
            e.Property(o => o.IdempotencyKey).HasMaxLength(64);
            e.Property(o => o.RowVersion).IsRowVersion();
            // the same key twice from one customer is the same order: the database says so, not just the code
            e.HasIndex(o => new { o.UserId, o.IdempotencyKey }).IsUnique();
            e.HasIndex(o => new { o.UserId, o.PlacedAt });
            // the admin list: "all paid orders, newest first"
            e.HasIndex(o => new { o.Status, o.PlacedAt });
            e.ComplexProperty(o => o.Address, a =>
            {
                a.Property(x => x.FullName).HasMaxLength(100);
                a.Property(x => x.Line1).HasMaxLength(200);
                a.Property(x => x.Line2).HasMaxLength(200);
                a.Property(x => x.City).HasMaxLength(100);
                a.Property(x => x.State).HasMaxLength(100);
                a.Property(x => x.PostalCode).HasMaxLength(20);
                a.Property(x => x.Country).HasMaxLength(100);
                a.Property(x => x.Phone).HasMaxLength(30);
            });
            // orders are history: a customer or almacén with orders can't be deleted
            e.HasOne(o => o.User).WithMany().HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(o => o.Warehouse).WithMany().HasForeignKey(o => o.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Orders_Amounts", "[Subtotal] >= 0 AND [ShippingCost] >= 0 AND [Total] = [Subtotal] + [ShippingCost]");
                // a shipped order always has a ship date, and only a shipped one does
                t.HasCheckConstraint("CK_Orders_ShippedAt",
                    "([Status] = 'Shipped' AND [ShippedAt] IS NOT NULL) OR ([Status] <> 'Shipped' AND [ShippedAt] IS NULL)");
                // a dispute is all three columns or none
                t.HasCheckConstraint("CK_Orders_Dispute",
                    "([DisputeId] IS NULL AND [DisputeStatus] IS NULL AND [DisputeUpdatedAt] IS NULL) OR " +
                    "([DisputeId] IS NOT NULL AND [DisputeStatus] IS NOT NULL AND [DisputeUpdatedAt] IS NOT NULL)");
            });
        });

        b.Entity<OrderLine>(e =>
        {
            e.HasKey(l => new { l.OrderId, l.LineNumber });
            e.Property(l => l.Sku).HasMaxLength(64);
            e.Property(l => l.ProductName).HasMaxLength(200);
            e.Property(l => l.VariantName).HasMaxLength(100);
            e.Property(l => l.UnitPrice).HasPrecision(10, 2);
            e.Property(l => l.LineTotal).HasPrecision(10, 2);
            e.HasOne(l => l.Order).WithMany(o => o.Lines).HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
            // deleting a variant keeps the line (with its snapshot) and forgets the link
            e.HasOne(l => l.Variant).WithMany().HasForeignKey(l => l.VariantId).OnDelete(DeleteBehavior.SetNull);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_OrderLines_Quantity", "[Quantity] >= 1");
                t.HasCheckConstraint("CK_OrderLines_LineTotal", "[LineTotal] = [UnitPrice] * [Quantity]");
            });
        });

        b.Entity<OrderEvent>(e =>
        {
            e.Property(ev => ev.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(ev => ev.Note).HasMaxLength(200);
            e.HasIndex(ev => new { ev.OrderId, ev.At });
            e.HasOne(ev => ev.Order).WithMany(o => o.Events).HasForeignKey(ev => ev.OrderId).OnDelete(DeleteBehavior.Cascade);
            // events are history: an admin who changed orders can't be deleted
            e.HasOne(ev => ev.By).WithMany().HasForeignKey(ev => ev.ById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StripeEvent>(e =>
        {
            e.Property(x => x.Id).HasMaxLength(100);
            e.Property(x => x.Type).HasMaxLength(100);
        });

        b.Entity<UnmatchedPayment>(e =>
        {
            e.HasKey(x => x.PaymentIntentId);
            e.Property(x => x.PaymentIntentId).HasMaxLength(100);
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.RefundId).HasMaxLength(100);
            // the job's query: "still open, oldest first"; resolved rows stay as history and out of the index
            e.HasIndex(x => x.CreatedAt).HasFilter("[ResolvedAt] IS NULL");
            // a refund is a way of resolving it, so a refunded row is always resolved
            e.ToTable(t => t.HasCheckConstraint("CK_UnmatchedPayments_Refund", "[RefundId] IS NULL OR [ResolvedAt] IS NOT NULL"));
        });
    }
}
