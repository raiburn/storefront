using Microsoft.EntityFrameworkCore;

namespace Storefront.Api.Data;

/// <summary>Sample catalog for local development and tests. Only runs on an empty database.</summary>
public static class SeedData
{
    public static async Task EnsureSeededAsync(StoreDbContext db, CancellationToken ct = default)
    {
        if (await db.Categories.AnyAsync(ct)) return;

        var outerwear = new Category { Name = "Outerwear", Slug = "outerwear" };
        var shirts = new Category { Name = "Shirts", Slug = "shirts" };
        var bags = new Category { Name = "Bags", Slug = "bags" };

        db.Products.AddRange(
            new Product
            {
                Name = "Canvas Work Jacket", Slug = "canvas-work-jacket", Category = outerwear,
                Description = "Heavy cotton canvas jacket with a quilted lining and riveted pockets.",
                Variants =
                [
                    new() { Sku = "JKT-CNV-M-BRN", Name = "M / Brown", Price = 129.00m },
                    new() { Sku = "JKT-CNV-L-BRN", Name = "L / Brown", Price = 129.00m },
                ],
            },
            new Product
            {
                Name = "Packable Rain Shell", Slug = "packable-rain-shell", Category = outerwear,
                Description = "Waterproof shell that folds into its own chest pocket.",
                Variants = [new() { Sku = "JKT-RAIN-M-NVY", Name = "M / Navy", Price = 89.50m }],
            },
            new Product
            {
                Name = "Flannel Shirt", Slug = "flannel-shirt", Category = shirts,
                Description = "Brushed flannel shirt, long tail so it stays tucked.",
                Variants =
                [
                    new() { Sku = "SHT-FLN-M-RED", Name = "M / Red plaid", Price = 49.00m },
                    new() { Sku = "SHT-FLN-L-GRN", Name = "L / Green plaid", Price = 49.00m },
                ],
            },
            new Product
            {
                Name = "Waxed Canvas Tote", Slug = "waxed-canvas-tote", Category = bags,
                Description = "Water-resistant tote with leather handles.",
                Variants = [new() { Sku = "BAG-TOTE-OLV", Name = "Olive", Price = 64.00m }],
            },
            new Product
            {
                Name = "Discontinued Vest", Slug = "discontinued-vest", Category = outerwear, IsActive = false,
                Variants = [new() { Sku = "VST-OLD-M", Name = "M", Price = 40.00m }],
            });

        await db.SaveChangesAsync(ct);

        // stock goes into the MAIN almacén (the migration creates it) with an opening balance, like migrated data
        var main = await db.Warehouses.SingleAsync(w => w.Code == "MAIN", ct);
        var variants = await db.ProductVariants.ToListAsync(ct);
        foreach (var v in variants)
        {
            var units = OpeningStock[v.Sku];
            db.InventoryLevels.Add(new InventoryLevel { WarehouseId = main.Id, VariantId = v.Id, OnHand = units, ReorderPoint = 5 });
            if (units > 0)
                db.StockMovements.Add(new StockMovement
                {
                    WarehouseId = main.Id, VariantId = v.Id, Type = MovementType.OpeningBalance,
                    Quantity = units, OnHandAfter = units, Reason = "Opening balance",
                });
        }
        await db.SaveChangesAsync(ct);
    }

    private static readonly Dictionary<string, int> OpeningStock = new()
    {
        ["JKT-CNV-M-BRN"] = 12,
        ["JKT-CNV-L-BRN"] = 0,
        ["JKT-RAIN-M-NVY"] = 7,
        ["SHT-FLN-M-RED"] = 20,
        ["SHT-FLN-L-GRN"] = 4,
        ["BAG-TOTE-OLV"] = 9,
        ["VST-OLD-M"] = 3,
    };
}
