using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Catalog;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>
/// The almacén rules the database itself enforces (spec rules 1, 3, 7, 9 and the one-fulfillment decision).
/// Tests that would change shared data run in a transaction that is never committed,
/// or use their own inactive almacén so the catalog tests don't see them.
/// </summary>
[Collection("api")]
public class InventoryDataTests(ApiFactory api)
{
    private StoreDbContext NewDb() => api.Services.CreateScope().ServiceProvider.GetRequiredService<StoreDbContext>();

    private static async Task<int> VariantId(StoreDbContext db, string sku) =>
        await db.ProductVariants.Where(v => v.Sku == sku).Select(v => v.Id).SingleAsync();

    [Fact]
    public async Task Main_almacen_exists_and_ships_online_orders()
    {
        await using var db = NewDb();
        var main = await db.Warehouses.SingleAsync(w => w.Code == "MAIN");
        Assert.True(main.IsActive);
        Assert.True(main.IsFulfillment);
    }

    [Fact]
    public async Task Every_unit_on_hand_is_explained_by_the_ledger()
    {
        await using var db = NewDb();
        // MAIN only: the other tests here write to their own almacenes directly, skipping the ledger on purpose
        var mismatches = await db.InventoryLevels
            .Where(i => i.Warehouse.Code == "MAIN")
            .Where(i => i.OnHand != db.StockMovements.Where(m => m.WarehouseId == i.WarehouseId && m.VariantId == i.VariantId).Sum(m => m.Quantity))
            .CountAsync();
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public async Task Reserved_can_not_exceed_on_hand()
    {
        await api.RolledBack(async db =>
        {
            var level = await db.InventoryLevels.FirstAsync(i => i.Warehouse.Code == "MAIN");
            level.Reserved = level.OnHand + 1;

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains("CK_InventoryLevels_Reserved", ex.InnerException!.Message);
        });
    }

    [Fact]
    public async Task On_hand_can_not_go_negative()
    {
        await api.RolledBack(async db =>
        {
            var level = await db.InventoryLevels.FirstAsync(i => i.Warehouse.Code == "MAIN");
            level.OnHand = -1;

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains("CK_InventoryLevels_OnHand", ex.InnerException!.Message);
        });
    }

    [Fact]
    public async Task Almacen_codes_are_unique()
    {
        await api.RolledBack(async db =>
        {
            db.Warehouses.Add(new Warehouse { Code = "MAIN", Name = "Copy" });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains("IX_Warehouses_Code", ex.InnerException!.Message);
        });
    }

    [Fact]
    public async Task Only_one_almacen_can_ship_online_orders()
    {
        await api.RolledBack(async db =>
        {
            db.Warehouses.Add(new Warehouse { Code = "T-SHIP", Name = "Second shipper", IsFulfillment = true });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains("IX_Warehouses_IsFulfillment", ex.InnerException!.Message);
        });
    }

    [Fact]
    public async Task A_stale_update_loses_instead_of_overwriting()
    {
        int levelId;
        await using (var setup = NewDb())
        {
            var w = new Warehouse { Code = "T-CONC", Name = "Concurrency test", IsActive = false };
            setup.Warehouses.Add(w);
            await setup.SaveChangesAsync();
            var level = new InventoryLevel { WarehouseId = w.Id, VariantId = await VariantId(setup, "BAG-TOTE-OLV"), OnHand = 10 };
            setup.InventoryLevels.Add(level);
            await setup.SaveChangesAsync();
            levelId = level.Id;
        }

        // two requests read the same row (same RowVersion)…
        await using var first = NewDb();
        await using var second = NewDb();
        var a = await first.InventoryLevels.SingleAsync(i => i.Id == levelId);
        var b = await second.InventoryLevels.SingleAsync(i => i.Id == levelId);

        // …the first one saves and SQL Server bumps RowVersion…
        a.OnHand -= 8;
        await first.SaveChangesAsync();

        // …so the second one's UPDATE … WHERE RowVersion = @old matches no row
        b.OnHand -= 8;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = NewDb();
        Assert.Equal(2, (await check.InventoryLevels.SingleAsync(i => i.Id == levelId)).OnHand);
    }

    [Fact]
    public async Task Stock_in_an_inactive_almacen_does_not_count_for_the_storefront()
    {
        await using (var db = NewDb())
        {
            var w = new Warehouse { Code = "T-OFF", Name = "Closed store", IsActive = false };
            db.Warehouses.Add(w);
            await db.SaveChangesAsync();
            // the L jacket has 0 in MAIN; 50 here must not make it sellable
            db.InventoryLevels.Add(new InventoryLevel { WarehouseId = w.Id, VariantId = await VariantId(db, "JKT-CNV-L-BRN"), OnHand = 50 });
            await db.SaveChangesAsync();
        }

        var jacket = await api.CreateClient().GetFromJsonAsync<ProductDetailDto>("/api/products/canvas-work-jacket");
        Assert.Equal(0, jacket!.Variants.Single(v => v.Sku == "JKT-CNV-L-BRN").Stock);
        Assert.Equal(12, jacket.Variants.Single(v => v.Sku == "JKT-CNV-M-BRN").Stock);
    }

    [Fact]
    public async Task Storefront_stock_counts_only_the_almacen_that_ships() => await api.RolledBack(async db =>
    {
        // cart spec, decision 3 (replaces almacén rule 9): units elsewhere can't ship online, so the shop doesn't show them
        var lJacket = await VariantId(db, "JKT-CNV-L-BRN"); // 0 in MAIN
        var side = new Warehouse { Code = "T-SIDE", Name = "Active, doesn't ship" };
        db.Warehouses.Add(side);
        await db.SaveChangesAsync();
        db.InventoryLevels.Add(new InventoryLevel { WarehouseId = side.Id, VariantId = lJacket, OnHand = 50 });
        await db.SaveChangesAsync();

        var catalog = new CatalogService(db);
        async Task<int> ShopStock() =>
            (await catalog.GetProductAsync("canvas-work-jacket", default))!.Variants.Single(v => v.Sku == "JKT-CNV-L-BRN").Stock;

        Assert.Equal(0, await ShopStock());

        var main = await db.InventoryLevels.SingleAsync(i => i.VariantId == lJacket && i.Warehouse.IsFulfillment);
        main.OnHand = 5;
        main.Reserved = 2;
        await db.SaveChangesAsync();
        Assert.Equal(3, await ShopStock()); // available = on hand − reserved
    });
}
