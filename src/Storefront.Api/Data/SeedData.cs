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
                    new() { Sku = "JKT-CNV-M-BRN", Name = "M / Brown", Price = 129.00m, Stock = 12 },
                    new() { Sku = "JKT-CNV-L-BRN", Name = "L / Brown", Price = 129.00m, Stock = 0 },
                ],
            },
            new Product
            {
                Name = "Packable Rain Shell", Slug = "packable-rain-shell", Category = outerwear,
                Description = "Waterproof shell that folds into its own chest pocket.",
                Variants = [new() { Sku = "JKT-RAIN-M-NVY", Name = "M / Navy", Price = 89.50m, Stock = 7 }],
            },
            new Product
            {
                Name = "Flannel Shirt", Slug = "flannel-shirt", Category = shirts,
                Description = "Brushed flannel shirt, long tail so it stays tucked.",
                Variants =
                [
                    new() { Sku = "SHT-FLN-M-RED", Name = "M / Red plaid", Price = 49.00m, Stock = 20 },
                    new() { Sku = "SHT-FLN-L-GRN", Name = "L / Green plaid", Price = 49.00m, Stock = 4 },
                ],
            },
            new Product
            {
                Name = "Waxed Canvas Tote", Slug = "waxed-canvas-tote", Category = bags,
                Description = "Water-resistant tote with leather handles.",
                Variants = [new() { Sku = "BAG-TOTE-OLV", Name = "Olive", Price = 64.00m, Stock = 9 }],
            },
            new Product
            {
                Name = "Discontinued Vest", Slug = "discontinued-vest", Category = outerwear, IsActive = false,
                Variants = [new() { Sku = "VST-OLD-M", Name = "M", Price = 40.00m, Stock = 3 }],
            });

        await db.SaveChangesAsync(ct);
    }
}
