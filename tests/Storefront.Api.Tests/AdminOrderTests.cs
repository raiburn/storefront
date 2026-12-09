using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Data;
using Storefront.Api.Inventory;
using Storefront.Api.Orders;

namespace Storefront.Api.Tests;

/// <summary>Admin orders: listing every customer's orders, shipping (reservation → Issue movement) and cancelling for the store.</summary>
[Collection("api")]
public class AdminOrderTests(ApiFactory api) : OrderTestBase(api)
{
    // ---- helpers ----

    private async Task<Customer> SignIn(string email, string password)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email, password });
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        return new Customer(_client, auth.AccessToken);
    }

    private async Task<string> AdminName()
    {
        using var scope = Api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        return await db.Users.Where(u => u.Email == ApiFactory.AdminEmail).Select(u => u.DisplayName).SingleAsync();
    }

    private Task<Customer> Admin() => SignIn(ApiFactory.AdminEmail, ApiFactory.AdminPassword);

    /// <summary>A new customer with one paid order for `quantity` units of a fresh product that had `onHand` in MAIN.</summary>
    private async Task<(Customer Customer, string Email, OrderDto Order, string Sku)> PaidOrder(int onHand = 10, int quantity = 2)
    {
        var sku = await Stocked(onHand);
        var (me, email) = await NamedCustomer();
        await me.Add(sku, quantity);
        return (me, email, await me.PlaceOk((await me.Quote()).Total), sku);
    }

    private async Task<(Customer, string Email)> NamedCustomer()
    {
        var email = $"admin-order-{Guid.NewGuid():N}@example.com";
        await _client.PostAsJsonAsync("/api/auth/register", new { email, password = "correct-horse", displayName = "Buyer" });
        return (await SignIn(email, "correct-horse"), email);
    }

    private static async Task<T> Read<T>(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.Equal(expected, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static Task<HttpResponseMessage> Ship(Customer admin, string number, object? body = null) =>
        admin.Send(HttpMethod.Post, $"/api/admin/orders/{number}/ship", body ?? new { });

    // ---- rule 1: admins only ----

    [Fact]
    public async Task Admin_orders_need_the_admin_role()
    {
        var (me, _, order, _) = await PaidOrder();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/admin/orders")).StatusCode);

        foreach (var (method, url) in new[]
        {
            (HttpMethod.Get, "/api/admin/orders"),
            (HttpMethod.Get, $"/api/admin/orders/{order.Number}"),
            (HttpMethod.Post, $"/api/admin/orders/{order.Number}/ship"),
            (HttpMethod.Post, $"/api/admin/orders/{order.Number}/cancel"),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await me.Send(method, url, new { reason = "x" })).StatusCode);
        }
        Assert.Equal(OrderStatus.Paid, (await me.Get<OrderDto>($"/api/orders/{order.Number}")).Status);
    }

    // ---- rules 2 and 3: the list and its filters ----

    [Fact]
    public async Task The_list_shows_every_customers_orders_newest_first()
    {
        var (_, firstEmail, first, _) = await PaidOrder();
        var (_, secondEmail, second, _) = await PaidOrder();

        var page = await (await Admin()).Get<PagedResult<AdminOrderSummaryDto>>("/api/admin/orders?pageSize=50");
        var numbers = page.Items.Select(o => o.Number).ToList();
        Assert.Contains(first.Number, numbers);
        Assert.True(numbers.IndexOf(second.Number) < numbers.IndexOf(first.Number), "newest first");

        var row = page.Items.Single(o => o.Number == first.Number);
        Assert.Equal((firstEmail, OrderStatus.Paid, 2, first.Total), (row.CustomerEmail, row.Status, row.ItemCount, row.Total));
        Assert.Equal(secondEmail, page.Items.Single(o => o.Number == second.Number).CustomerEmail);
    }

    [Fact]
    public async Task The_list_filters_by_status_and_by_number_or_email()
    {
        var admin = await Admin();
        var sku = await Stocked(10);
        var (me, email) = await NamedCustomer();
        await me.Add(sku, 1);
        var shipped = await me.PlaceOk((await me.Quote()).Total);
        await me.Add(sku, 1);
        var paid = await me.PlaceOk((await me.Quote()).Total);
        Assert.Equal(HttpStatusCode.OK, (await Ship(admin, shipped.Number)).StatusCode);

        // the email, in other case, combined with a status
        var search = Uri.EscapeDataString(email.ToUpperInvariant());
        var onlyShipped = await admin.Get<PagedResult<AdminOrderSummaryDto>>($"/api/admin/orders?q={search}&status=Shipped");
        Assert.Equal([shipped.Number], onlyShipped.Items.Select(o => o.Number));
        var onlyPaid = await admin.Get<PagedResult<AdminOrderSummaryDto>>($"/api/admin/orders?q={search}&status=paid");
        Assert.Equal([paid.Number], onlyPaid.Items.Select(o => o.Number));

        // part of the number
        var byNumber = await admin.Get<PagedResult<AdminOrderSummaryDto>>($"/api/admin/orders?q={paid.Number[3..]}");
        Assert.Equal([paid.Number], byNumber.Items.Select(o => o.Number));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Send(HttpMethod.Get, "/api/admin/orders?status=lost")).StatusCode);
    }

    // ---- rule 4: the admin detail ----

    [Fact]
    public async Task The_admin_detail_adds_customer_almacen_payment_and_actions()
    {
        var (_, email, order, _) = await PaidOrder();
        var admin = await Admin();

        var detail = await admin.Get<AdminOrderDto>($"/api/admin/orders/{order.Number}");
        Assert.Equal((email, "MAIN", true, true), (detail.CustomerEmail, detail.Warehouse, detail.CanShip, detail.Order.CanCancel));
        Assert.Equal(order.Number, detail.Order.Number);
        Assert.StartsWith("fake_ch_", detail.PaymentId);
        Assert.Null(detail.RefundId);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.Send(HttpMethod.Get, "/api/admin/orders/SF-000000")).StatusCode);
    }

    // ---- rules 6, 9 and 12: shipping ----

    [Fact]
    public async Task Shipping_turns_the_reservation_into_an_issue_movement()
    {
        var (me, _, order, sku) = await PaidOrder(onHand: 10, quantity: 3);
        Assert.Equal((10, 3), await Stock(sku));
        var admin = await Admin();

        var shipped = await Read<AdminOrderDto>(await Ship(admin, order.Number, new { carrier = " DHL ", trackingNumber = "JD0146000033" }));

        Assert.Equal((7, 0), await Stock(sku)); // on hand and reserved both dropped by 3
        Assert.Equal((OrderStatus.Shipped, false, false), (shipped.Order.Status, shipped.CanShip, shipped.Order.CanCancel));
        Assert.Equal(("DHL", "JD0146000033"), (shipped.Order.Carrier, shipped.Order.TrackingNumber));
        Assert.NotNull(shipped.Order.ShippedAt);
        Assert.Equal(OrderStatus.Shipped, shipped.Order.Events[^1].Status);

        // the ledger says why the stock left, and who sent it; filtering by the order number finds it
        var ledger = await admin.Get<PagedResult<MovementDto>>($"/api/inventory/movements?reference={order.Number}");
        var issue = Assert.Single(ledger.Items);
        Assert.Equal((sku, MovementType.Issue, -3, 7, order.Number, await AdminName()),
            (issue.Sku, issue.Type, issue.Quantity, issue.OnHandAfter, issue.Reference, issue.CreatedBy));

        // the customer sees it shipped, with the tracking number
        var mine = await me.Get<OrderDto>($"/api/orders/{order.Number}");
        Assert.Equal((OrderStatus.Shipped, "DHL", "JD0146000033"), (mine.Status, mine.Carrier, mine.TrackingNumber));
    }

    [Fact]
    public async Task Tracking_is_optional_and_limited_in_length()
    {
        var (_, _, order, _) = await PaidOrder();
        var admin = await Admin();

        var tooLong = await Ship(admin, order.Number, new { carrier = new string('x', StoreDbContext.MaxCarrierLength + 1) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("Carrier", (await tooLong.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);

        // no body at all, or blank fields, ship without tracking
        var res = await admin.Send(HttpMethod.Post, $"/api/admin/orders/{order.Number}/ship");
        var shipped = await Read<AdminOrderDto>(res);
        Assert.Equal((OrderStatus.Shipped, null, null), (shipped.Order.Status, shipped.Order.Carrier, shipped.Order.TrackingNumber));
    }

    // ---- rule 5: only a paid order ships ----

    [Fact]
    public async Task A_shipped_or_cancelled_order_cant_be_shipped()
    {
        var admin = await Admin();
        var (_, _, shipped, shippedSku) = await PaidOrder(quantity: 2);
        Assert.Equal(HttpStatusCode.OK, (await Ship(admin, shipped.Number)).StatusCode);
        var again = await Ship(admin, shipped.Number);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal((8, 0), await Stock(shippedSku)); // issued once, not twice

        var (me, _, cancelled, cancelledSku) = await PaidOrder();
        Assert.Equal(HttpStatusCode.OK, (await me.Send(HttpMethod.Post, $"/api/orders/{cancelled.Number}/cancel")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Ship(admin, cancelled.Number)).StatusCode);
        Assert.Equal((10, 0), await Stock(cancelledSku));

        Assert.Equal(HttpStatusCode.NotFound, (await Ship(admin, "SF-000000")).StatusCode);
    }

    // ---- rule 7: all or nothing ----

    [Fact]
    public async Task Shipping_fails_whole_when_a_reservation_is_gone()
    {
        var keep = await Stocked(10);
        var broken = await Stocked(10);
        var (me, _) = await NamedCustomer();
        await me.Add(keep, 1);
        await me.Add(broken, 1);
        var order = await me.PlaceOk((await me.Quote()).Total);

        // someone zeroed the reservation by hand
        using (var scope = Api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
            await db.InventoryLevels.Where(l => l.Variant.Sku == broken).ExecuteUpdateAsync(s => s.SetProperty(l => l.Reserved, 0));
        }

        var res = await Ship(await Admin(), order.Number);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(broken, await Title(res));
        Assert.Equal((10, 1), await Stock(keep)); // the first line's issue rolled back
        Assert.Equal((10, 0), await Stock(broken));
        Assert.Equal(OrderStatus.Paid, (await me.Get<OrderDto>($"/api/orders/{order.Number}")).Status);
    }

    // ---- rule 8: a deleted variant ----

    [Fact]
    public async Task A_line_without_its_variant_ships_without_a_movement()
    {
        var keep = await Stocked(10);
        var gone = await Stocked(10);
        var (me, _) = await NamedCustomer();
        await me.Add(keep, 1);
        await me.Add(gone, 1);
        var order = await me.PlaceOk((await me.Quote()).Total);
        using (var scope = Api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
            await db.OrderLines.Where(l => l.Order.Number == order.Number && l.Sku == gone)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.VariantId, (int?)null)); // what deleting the variant does
        }
        var admin = await Admin();

        var shipped = await Read<AdminOrderDto>(await Ship(admin, order.Number));

        Assert.Equal(OrderStatus.Shipped, shipped.Order.Status);
        Assert.Contains(gone, shipped.Order.Events[^1].Note);
        var ledger = await admin.Get<PagedResult<MovementDto>>($"/api/inventory/movements?reference={order.Number}");
        Assert.Equal([keep], ledger.Items.Select(m => m.Sku));
    }

    // ---- rule 10: customer cancel and admin ship at the same moment ----

    [Fact]
    public async Task A_cancel_and_a_ship_racing_leave_one_winner_and_consistent_stock()
    {
        var (me, _, order, sku) = await PaidOrder(onHand: 10, quantity: 2);
        var admin = await Admin();

        var results = await Task.WhenAll(
            Ship(admin, order.Number),
            me.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        var final = (await me.Get<OrderDto>($"/api/orders/{order.Number}")).Status;
        // shipped: 2 left the almacén. Cancelled: they went back to available. Never both, never neither.
        Assert.Equal(final == OrderStatus.Shipped ? (8, 0) : (10, 0), await Stock(sku));
        Assert.Equal(final == OrderStatus.Shipped ? HttpStatusCode.OK : HttpStatusCode.Conflict, results[0].StatusCode);
    }

    // ---- rule 11: the store cancels ----

    [Fact]
    public async Task The_store_can_cancel_a_paid_order_with_a_reason()
    {
        var (me, _, order, sku) = await PaidOrder(onHand: 10, quantity: 2);
        var admin = await Admin();
        var url = $"/api/admin/orders/{order.Number}/cancel";

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Send(HttpMethod.Post, url, new { reason = "  " })).StatusCode);

        var cancelled = await Read<AdminOrderDto>(await admin.Send(HttpMethod.Post, url, new { reason = "Damaged at packing" }));
        Assert.Equal(OrderStatus.Cancelled, cancelled.Order.Status);
        Assert.Contains("Damaged at packing", cancelled.Order.Events[^1].Note);
        Assert.Contains("store", cancelled.Order.Events[^1].Note);
        Assert.NotNull(cancelled.RefundId);
        Assert.True(Gateway.WasRefunded(cancelled.PaymentId!));
        Assert.Equal((10, 0), await Stock(sku));

        using (var scope = Api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
            var by = await db.OrderEvents.Where(e => e.Order.Number == order.Number && e.Status == OrderStatus.Cancelled).Select(e => e.By!.Email).SingleAsync();
            Assert.Equal(ApiFactory.AdminEmail, by);
        }

        Assert.Equal(OrderStatus.Cancelled, (await me.Get<OrderDto>($"/api/orders/{order.Number}")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Send(HttpMethod.Post, url, new { reason = "Again" })).StatusCode);
    }

    [Fact]
    public async Task A_shipped_order_cant_be_cancelled_by_anyone()
    {
        var (me, _, order, _) = await PaidOrder();
        var admin = await Admin();
        Assert.Equal(HttpStatusCode.OK, (await Ship(admin, order.Number)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.Send(HttpMethod.Post, $"/api/admin/orders/{order.Number}/cancel", new { reason = "Late" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await me.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel")).StatusCode);
    }
}
