using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>The cart rules the database enforces itself (spec rules 2, 3 and one cart per customer). Nothing here is committed.</summary>
[Collection("api")]
public class CartDataTests(ApiFactory api)
{
    private static Task<int> VariantId(StoreDbContext db, string sku) =>
        db.ProductVariants.Where(v => v.Sku == sku).Select(v => v.Id).SingleAsync();

    [Fact]
    public async Task A_variant_can_only_be_on_one_line_of_a_cart() => await api.RolledBack(async db =>
    {
        var cart = new Cart();
        var variant = await VariantId(db, "BAG-TOTE-OLV");
        db.Carts.Add(cart);
        await db.SaveChangesAsync();

        // a second line for the same variant, inserted with SQL so EF's own tracking can't catch it first
        await db.Database.ExecuteSqlAsync($"INSERT INTO CartItems (CartId, VariantId, Quantity, UnitPriceWhenAdded, AddedAt) VALUES ({cart.Id}, {variant}, 1, 64, SYSUTCDATETIME())");
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            db.Database.ExecuteSqlAsync($"INSERT INTO CartItems (CartId, VariantId, Quantity, UnitPriceWhenAdded, AddedAt) VALUES ({cart.Id}, {variant}, 2, 64, SYSUTCDATETIME())"));
        Assert.Contains("PK_CartItems", ex.Message);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(StoreDbContext.MaxCartQuantity + 1)]
    public async Task Line_quantity_stays_between_1_and_the_maximum(int quantity) => await api.RolledBack(async db =>
    {
        var cart = new Cart();
        cart.Items.Add(new CartItem { VariantId = await VariantId(db, "BAG-TOTE-OLV"), Quantity = quantity, UnitPriceWhenAdded = 64 });
        db.Carts.Add(cart);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_CartItems_Quantity", ex.InnerException!.Message);
    });

    [Fact]
    public async Task A_customer_has_at_most_one_cart_but_guests_have_many() => await api.RolledBack(async db =>
    {
        var userId = await db.Users.Select(u => u.Id).FirstAsync();
        db.Carts.AddRange(new Cart(), new Cart(), new Cart { UserId = userId }); // two guest carts are fine
        await db.SaveChangesAsync();

        db.Carts.Add(new Cart { UserId = userId });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("IX_Carts_UserId", ex.InnerException!.Message);
    });
}
