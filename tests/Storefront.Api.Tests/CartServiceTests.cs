using Microsoft.EntityFrameworkCore;
using Storefront.Api.Carts;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>
/// Rules 6–8: what the cart shows when stock, prices or products change after a line was added.
/// These change shared catalog data, so they call the service directly inside a transaction that's rolled back.
/// </summary>
[Collection("api")]
public class CartServiceTests(ApiFactory api)
{
    private static readonly CartOwner NewGuest = new(null, null);

    /// <summary>A guest cart with these lines, plus a way to read it back.</summary>
    private static async Task<Func<Task<CartDto>>> CartWith(StoreDbContext db, params (string Sku, int Quantity)[] lines)
    {
        var carts = new CartService(db, TimeProvider.System);
        Guid? id = null;
        foreach (var (sku, quantity) in lines)
        {
            var result = await carts.AddAsync(new CartOwner(null, id), sku, quantity, default);
            id ??= result.NewGuestCartId; // only the first add creates the cart
        }
        return () => carts.GetAsync(new CartOwner(null, id), default);
    }

    private static Task<InventoryLevel> MainLevel(StoreDbContext db, string sku) =>
        db.InventoryLevels.SingleAsync(i => i.Variant.Sku == sku && i.Warehouse.IsFulfillment);

    [Fact]
    public async Task Subtotal_is_exact_decimal_money() => await api.RolledBack(async db =>
    {
        var read = await CartWith(db, ("BAG-TOTE-OLV", 2), ("JKT-RAIN-M-NVY", 1)); // 2 × 64.00 + 89.50
        var cart = await read();
        Assert.Equal(217.50m, cart.Subtotal);
        Assert.Equal(3, cart.ItemCount);
    });

    [Fact]
    public async Task A_line_with_less_stock_than_it_asks_for_is_flagged_and_left_out_of_the_subtotal() => await api.RolledBack(async db =>
    {
        var read = await CartWith(db, ("SHT-FLN-L-GRN", 3), ("BAG-TOTE-OLV", 1));
        (await MainLevel(db, "SHT-FLN-L-GRN")).OnHand = 2;
        await db.SaveChangesAsync();

        var cart = await read();
        var shirt = cart.Items.Single(l => l.Sku == "SHT-FLN-L-GRN");
        Assert.Equal((CartProblem.NotEnoughStock, 2, 3), (shirt.Problem, shirt.Available, shirt.Quantity)); // the line stays as it was
        Assert.Equal((64m, true), (cart.Subtotal, cart.HasProblems));
    });

    [Fact]
    public async Task Sold_out_and_discontinued_lines_are_flagged() => await api.RolledBack(async db =>
    {
        var read = await CartWith(db, ("SHT-FLN-L-GRN", 1), ("BAG-TOTE-OLV", 1));
        (await MainLevel(db, "SHT-FLN-L-GRN")).OnHand = 0;
        (await db.Products.SingleAsync(p => p.Slug == "waxed-canvas-tote")).IsActive = false;
        await db.SaveChangesAsync();

        var cart = await read();
        Assert.Equal(
            [("SHT-FLN-L-GRN", (CartProblem?)CartProblem.OutOfStock), ("BAG-TOTE-OLV", CartProblem.Unavailable)],
            cart.Items.Select(l => (l.Sku, l.Problem)));
        Assert.Equal(0m, cart.Subtotal);
    });

    [Fact]
    public async Task Reserved_units_are_not_available_to_the_cart() => await api.RolledBack(async db =>
    {
        var level = await MainLevel(db, "SHT-FLN-L-GRN"); // 4 on hand
        level.Reserved = 3;
        await db.SaveChangesAsync();

        var carts = new CartService(db, TimeProvider.System);
        var ex = await Assert.ThrowsAsync<CartException>(() => carts.AddAsync(NewGuest, "SHT-FLN-L-GRN", 2, default));
        Assert.Equal("Only 1 of SHT-FLN-L-GRN available.", ex.Message);
    });

    [Fact]
    public async Task Prices_are_todays_with_a_note_when_they_changed() => await api.RolledBack(async db =>
    {
        var read = await CartWith(db, ("BAG-TOTE-OLV", 2));
        (await db.ProductVariants.SingleAsync(v => v.Sku == "BAG-TOTE-OLV")).Price = 59.99m;
        await db.SaveChangesAsync();

        var line = Assert.Single((await read()).Items);
        Assert.Equal((59.99m, 119.98m, (decimal?)64m), (line.UnitPrice, line.LineTotal, line.PreviousPrice));
    });

    [Fact]
    public async Task Stock_outside_the_shipping_almacen_can_not_be_added() => await api.RolledBack(async db =>
    {
        var side = new Warehouse { Code = "T-CART", Name = "Doesn't ship" };
        db.Warehouses.Add(side);
        await db.SaveChangesAsync();
        db.InventoryLevels.Add(new InventoryLevel { WarehouseId = side.Id, VariantId = (await db.ProductVariants.SingleAsync(v => v.Sku == "JKT-CNV-L-BRN")).Id, OnHand = 50 });
        await db.SaveChangesAsync();

        var carts = new CartService(db, TimeProvider.System);
        var ex = await Assert.ThrowsAsync<CartException>(() => carts.AddAsync(NewGuest, "JKT-CNV-L-BRN", 1, default));
        Assert.Equal(409, ex.Status);
    });
}
