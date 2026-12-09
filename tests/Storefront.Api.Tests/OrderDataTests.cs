using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Data;

namespace Storefront.Api.Tests;

/// <summary>What the database itself guarantees about orders. Each test is rolled back.</summary>
[Collection("api")]
public partial class OrderDataTests(ApiFactory api)
{
    [GeneratedRegex(@"^SF-(\d{6})$")]
    private static partial Regex OrderNumber();

    private static async Task<Order> NewOrder(StoreDbContext db, string key = "key-1", decimal subtotal = 98m, decimal shipping = 0m)
    {
        var userId = await db.Users.Select(u => u.Id).FirstAsync();
        var warehouseId = await db.Warehouses.Where(w => w.IsFulfillment).Select(w => w.Id).SingleAsync();
        var variant = await db.ProductVariants.SingleAsync(v => v.Sku == "SHT-FLN-M-RED");
        return new Order
        {
            UserId = userId,
            WarehouseId = warehouseId,
            Currency = "USD",
            IdempotencyKey = key,
            Subtotal = subtotal,
            ShippingCost = shipping,
            Total = subtotal + shipping,
            Address = new ShippingAddress { FullName = "Ana", Line1 = "Calle 1", City = "Hermosillo", State = "Sonora", PostalCode = "83000", Country = "Mexico", Phone = "6620000000" },
            Lines = [new OrderLine { LineNumber = 1, VariantId = variant.Id, Sku = variant.Sku, ProductName = "Flannel Shirt", VariantName = variant.Name, UnitPrice = 49m, Quantity = 2, LineTotal = 98m }],
        };
    }

    [Fact]
    public async Task Order_numbers_come_from_the_sequence_one_after_another() => await api.RolledBack(async db =>
    {
        var (a, b) = (await NewOrder(db, "a"), await NewOrder(db, "b"));
        db.Orders.AddRange(a, b);
        await db.SaveChangesAsync();

        // EF read the numbers SQL Server generated back into the objects
        var first = int.Parse(OrderNumber().Match(a.Number).Groups[1].Value);
        var second = int.Parse(OrderNumber().Match(b.Number).Groups[1].Value);
        Assert.True(first >= StoreDbContext.FirstOrderNumber);
        Assert.Equal(1, Math.Abs(second - first));
    });

    [Fact]
    public async Task A_customer_can_use_an_idempotency_key_only_once() => await api.RolledBack(async db =>
    {
        db.Orders.Add(await NewOrder(db, "same"));
        await db.SaveChangesAsync();
        db.Orders.Add(await NewOrder(db, "same"));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("IX_Orders_UserId_IdempotencyKey", ex.InnerException!.Message);
    });

    [Fact]
    public async Task The_total_must_be_subtotal_plus_shipping() => await api.RolledBack(async db =>
    {
        var order = await NewOrder(db, shipping: 5m);
        order.Total = 100m; // should be 103
        db.Orders.Add(order);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Orders_Amounts", ex.InnerException!.Message);
    });

    [Fact]
    public async Task A_line_total_must_be_price_times_quantity() => await api.RolledBack(async db =>
    {
        var order = await NewOrder(db);
        order.Lines[0].LineTotal = 97m;
        db.Orders.Add(order);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_OrderLines_LineTotal", ex.InnerException!.Message);
    });

    [Fact]
    public async Task Deleting_a_variant_keeps_the_order_line_and_its_snapshot() => await api.RolledBack(async db =>
    {
        var category = await db.Categories.FirstAsync();
        var product = new Product { Name = "Gone soon", Slug = $"gone-{Guid.NewGuid():N}", CategoryId = category.Id, Variants = [new() { Sku = $"GONE-{Guid.NewGuid():N}"[..20].ToUpperInvariant(), Name = "One size", Price = 10m }] };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var order = await NewOrder(db);
        order.Lines[0].VariantId = product.Variants[0].Id;
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        db.Products.Remove(product); // cascades to the variant
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var line = await db.OrderLines.SingleAsync(l => l.OrderId == order.Id);
        Assert.Null(line.VariantId);
        Assert.Equal(("SHT-FLN-M-RED", "Flannel Shirt", 49m, 2), (line.Sku, line.ProductName, line.UnitPrice, line.Quantity));
    });

    [Fact]
    public async Task The_address_is_stored_in_the_orders_table() => await api.RolledBack(async db =>
    {
        var order = await NewOrder(db);
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var city = await db.Database.SqlQuery<string>($"SELECT Address_City AS Value FROM Orders WHERE Id = {order.Id}").SingleAsync();
        Assert.Equal("Hermosillo", city);
    });

    [Theory]
    [InlineData(OrderStatus.Shipped, false)] // shipped without a date
    [InlineData(OrderStatus.Paid, true)]     // a date on an order that hasn't shipped
    public async Task Shipped_at_is_set_exactly_when_the_order_is_shipped(OrderStatus status, bool withDate) => await api.RolledBack(async db =>
    {
        var order = await NewOrder(db);
        order.Status = status;
        order.ShippedAt = withDate ? DateTime.UtcNow : null;
        db.Orders.Add(order);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_Orders_ShippedAt", ex.InnerException!.Message);
    });

    [Fact]
    public async Task A_shipped_order_keeps_its_carrier_tracking_and_who_shipped_it() => await api.RolledBack(async db =>
    {
        var order = await NewOrder(db);
        var adminId = order.UserId;
        order.Status = OrderStatus.Shipped;
        order.ShippedAt = DateTime.UtcNow;
        order.Carrier = "DHL";
        order.TrackingNumber = "JD0146000033";
        order.Events.Add(new OrderEvent { Status = OrderStatus.Shipped, ById = adminId, Note = "Shipped." });
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saved = await db.Orders.Include(o => o.Events).SingleAsync(o => o.Id == order.Id);
        Assert.Equal(("DHL", "JD0146000033"), (saved.Carrier, saved.TrackingNumber));
        Assert.Equal(adminId, saved.Events.Single().ById);
    });
}
