using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Storefront.Api.Accounts;
using Storefront.Api.Catalog;
using Storefront.Api.Data;
using Storefront.Api.Orders;

namespace Storefront.Api.Tests;

/// <summary>
/// POST /api/stripe/webhook. The events are built here and signed with the test secret exactly as Stripe signs them
/// (HMAC-SHA256 of "timestamp.body"), so these tests need no Stripe CLI and no network.
/// Orders are placed through the fake gateway; the webhook finds them by PaymentId whatever its prefix.
/// </summary>
[Collection("api")]
public class StripeWebhookTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Url = "/api/stripe/webhook";

    // ---------------- signature (rule 1) ----------------

    [Fact]
    public async Task A_correctly_signed_event_is_accepted()
    {
        var res = await Post(Event("customer.created", new { id = "cus_1", @object = "customer" }));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task No_signature_is_a_400()
    {
        var res = await _client.PostAsync(Url, new StringContent(Event("customer.created", new { id = "cus_1", @object = "customer" }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task A_signature_made_with_another_secret_is_a_400()
    {
        var res = await Post(Event("customer.created", new { id = "cus_1", @object = "customer" }), secret: "whsec_someone_else");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task A_body_changed_after_signing_is_a_400_and_changes_nothing()
    {
        var (_, order) = await PaidOrder();
        var json = Refunded(order);
        var header = Sign(json, ApiFactory.WebhookSecret, DateTimeOffset.UtcNow);
        var tampered = json.Replace("\"amount_refunded\"", "\"amount_refunded\" ");

        var res = await Post(tampered, header: header);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(OrderStatus.Paid, (await Load(order.Number)).Status);
    }

    [Fact]
    public async Task A_signature_older_than_five_minutes_is_a_400()
    {
        var json = Event("customer.created", new { id = "cus_1", @object = "customer" });
        var res = await Post(json, header: Sign(json, ApiFactory.WebhookSecret, DateTimeOffset.UtcNow.AddMinutes(-6)));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    // ---------------- once, ignored, off (rules 2, 3, 9, 10) ----------------

    [Fact]
    public async Task Event_types_we_dont_handle_are_a_200_and_not_saved()
    {
        var json = Event("customer.created", new { id = "cus_1", @object = "customer" }, out var id);
        Assert.Equal(HttpStatusCode.OK, (await Post(json)).StatusCode);
        Assert.False(await Saved(id));
    }

    [Fact]
    public async Task A_payment_we_dont_know_is_a_200_and_not_saved()
    {
        var json = Event("charge.refunded", Charge("pi_from_another_app", amount: 1000, refunded: 1000), out var id);
        Assert.Equal(HttpStatusCode.OK, (await Post(json)).StatusCode);
        Assert.False(await Saved(id));
    }

    [Fact]
    public async Task The_same_event_twice_is_handled_once()
    {
        var (sku, order) = await PaidOrder(onHand: 10, quantity: 2);
        var json = Refunded(order, out var id);

        Assert.Equal(HttpStatusCode.OK, (await Post(json)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(json)).StatusCode);

        Assert.True(await Saved(id));
        Assert.Equal((10, 0), await Stock(sku)); // released once, not twice
        Assert.Single((await Load(order.Number)).Events, e => e.Note!.StartsWith("Stripe:"));
    }

    [Fact]
    public async Task Two_copies_at_the_same_moment_are_handled_once()
    {
        // two orders for the same SKU, so a double release would show: Reserved would drop by 4 instead of 2
        var sku = await Stocked(10);
        var first = await NewCustomer();
        await first.Add(sku, 2);
        var placed = await first.PlaceOk((await first.Quote()).Total);
        var order = new Placed(placed, (await Load(placed.Number)).PaymentId!, first);
        var second = await NewCustomer();
        await second.Add(sku, 2);
        await second.PlaceOk((await second.Quote()).Total);
        var json = Refunded(order);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Post(json, client: Api.Client())));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal((10, 2), await Stock(sku));
        Assert.Single((await Load(order.Number)).Events, e => e.Note!.StartsWith("Stripe:"));
    }

    [Fact]
    public async Task Without_a_webhook_secret_the_endpoint_is_off()
    {
        using var noSecret = Api.WithWebHostBuilder(b => b.UseSetting("Payments:Stripe:WebhookSecret", ""));
        var json = Event("customer.created", new { id = "cus_1", @object = "customer" });
        var res = await noSecret.CreateClient().SendAsync(Request(json, Sign(json, ApiFactory.WebhookSecret, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    // ---------------- charge.refunded (rule 5) ----------------

    [Fact]
    public async Task A_full_refund_in_Stripe_cancels_a_paid_order_and_releases_its_stock()
    {
        var (sku, order) = await PaidOrder(onHand: 10, quantity: 3);
        Assert.Equal((10, 3), await Stock(sku));

        await PostOk(Refunded(order, refundId: "re_dashboard"));

        var after = await Load(order.Number);
        Assert.Equal(OrderStatus.Cancelled, after.Status);
        Assert.Equal("re_dashboard", after.RefundId);
        Assert.Contains(after.Events, e => e.Status == OrderStatus.Cancelled && e.Note!.Contains("Refunded in Stripe"));
        Assert.Equal((10, 0), await Stock(sku));
    }

    [Fact]
    public async Task A_partial_refund_is_recorded_and_the_order_stays_paid()
    {
        var (sku, order) = await PaidOrder(onHand: 10, quantity: 2);

        await PostOk(Event("charge.refunded", Charge(order.PaymentId, Cents(order.Total), refunded: 500)));

        var after = await Load(order.Number);
        Assert.Equal(OrderStatus.Paid, after.Status);
        Assert.Contains(after.Events, e => e.Note!.Contains("Partial refund of 5.00"));
        Assert.Equal((10, 2), await Stock(sku));
    }

    [Fact]
    public async Task A_refund_after_shipping_is_recorded_and_the_order_stays_shipped()
    {
        var (_, order) = await PaidOrder();
        var admin = await Admin();
        Assert.Equal(HttpStatusCode.OK, (await admin.Send(HttpMethod.Post, $"/api/admin/orders/{order.Number}/ship", new { })).StatusCode);

        await PostOk(Refunded(order, refundId: "re_after_ship"));

        var after = await Load(order.Number);
        Assert.Equal(OrderStatus.Shipped, after.Status);
        Assert.Equal("re_after_ship", after.RefundId);
        Assert.Contains(after.Events, e => e.Note!.Contains("Refunded in Stripe after shipping"));
    }

    [Fact]
    public async Task The_echo_of_our_own_refund_changes_nothing()
    {
        var (sku, order) = await PaidOrder(onHand: 10, quantity: 2);
        Assert.Equal(HttpStatusCode.OK, (await order.Customer.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel")).StatusCode);
        var before = await Load(order.Number);

        await PostOk(Refunded(order, refundId: before.RefundId!));

        var after = await Load(order.Number);
        Assert.Equal(before.Events.Count, after.Events.Count);
        Assert.Equal((10, 0), await Stock(sku));
    }

    // ---------------- disputes (rule 6) ----------------

    [Fact]
    public async Task A_dispute_is_recorded_and_blocks_shipping_and_cancelling()
    {
        var (_, order) = await PaidOrder();

        await PostOk(Event("charge.dispute.created", Dispute(order.PaymentId, "needs_response")));

        var after = await Load(order.Number);
        Assert.Equal("needs_response", after.DisputeStatus);
        Assert.Contains(after.Events, e => e.Note!.Contains("disputed"));

        var admin = await Admin();
        var detail = await admin.Get<AdminOrderDto>($"/api/admin/orders/{order.Number}");
        Assert.True(detail.DisputeOpen);
        Assert.False(detail.CanShip);
        Assert.False(detail.Order.CanCancel);
        Assert.Equal("needs_response", detail.DisputeStatus);

        var list = await admin.Get<PagedResult<AdminOrderSummaryDto>>($"/api/admin/orders?q={order.Number}");
        Assert.True(Assert.Single(list.Items).DisputeOpen);

        var ship = await admin.Send(HttpMethod.Post, $"/api/admin/orders/{order.Number}/ship", new { });
        Assert.Equal(HttpStatusCode.Conflict, ship.StatusCode);
        Assert.Contains("dispute", await Title(ship));
        var cancel = await order.Customer.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
    }

    [Fact]
    public async Task A_won_dispute_unblocks_shipping()
    {
        var (_, order) = await PaidOrder();
        var t = DateTimeOffset.UtcNow;
        await PostOk(Event("charge.dispute.created", Dispute(order.PaymentId, "needs_response"), created: t));
        await PostOk(Event("charge.dispute.closed", Dispute(order.PaymentId, "won"), created: t.AddMinutes(1)));

        var detail = await (await Admin()).Get<AdminOrderDto>($"/api/admin/orders/{order.Number}");
        Assert.False(detail.DisputeOpen);
        Assert.True(detail.CanShip);
    }

    [Fact]
    public async Task An_older_dispute_event_arriving_late_doesnt_overwrite_a_newer_one()
    {
        var (_, order) = await PaidOrder();
        var t = DateTimeOffset.UtcNow;
        await PostOk(Event("charge.dispute.closed", Dispute(order.PaymentId, "won"), created: t.AddMinutes(1)));
        await PostOk(Event("charge.dispute.created", Dispute(order.PaymentId, "needs_response"), created: t));

        Assert.Equal("won", (await Load(order.Number)).DisputeStatus);
    }

    // ---------------- refund.failed (rule 7) ----------------

    [Fact]
    public async Task A_failed_refund_is_recorded_for_the_admin()
    {
        var (_, order) = await PaidOrder();
        await order.Customer.Send(HttpMethod.Post, $"/api/orders/{order.Number}/cancel");

        await PostOk(Event("refund.failed", new
        {
            id = "re_failed", @object = "refund", payment_intent = order.PaymentId, amount = Cents(order.Total),
            currency = "usd", status = "failed", failure_reason = "expired_or_canceled_card",
        }));

        var detail = await (await Admin()).Get<AdminOrderDto>($"/api/admin/orders/{order.Number}");
        Assert.Equal("expired_or_canceled_card", detail.RefundFailure);
        Assert.Contains(detail.Order.Events, e => e.Note!.Contains("Refund failed"));
    }

    // ---------------- orphan charges (rule 8) ----------------

    [Fact]
    public async Task A_succeeded_payment_with_no_order_is_recorded_as_unmatched()
    {
        var intentId = "pi_orphan_" + Guid.NewGuid().ToString("N")[..12];
        await PostOk(Event("payment_intent.succeeded", Intent(intentId, 4550, ours: true)));

        var row = await Unmatched(intentId);
        Assert.NotNull(row);
        Assert.Equal(45.50m, row.Amount);
        Assert.Equal("USD", row.Currency);
        Assert.Null(row.ResolvedAt);
    }

    [Fact]
    public async Task A_succeeded_payment_that_has_its_order_is_not_unmatched()
    {
        var (_, order) = await PaidOrder();
        await PostOk(Event("payment_intent.succeeded", Intent(order.PaymentId, Cents(order.Total), ours: true)));
        Assert.Null(await Unmatched(order.PaymentId));
    }

    [Fact]
    public async Task A_payment_made_by_another_app_is_ignored()
    {
        var intentId = "pi_not_ours_" + Guid.NewGuid().ToString("N")[..12];
        var json = Event("payment_intent.succeeded", Intent(intentId, 1000, ours: false), out var id);
        await PostOk(json);
        Assert.Null(await Unmatched(intentId));
        Assert.False(await Saved(id));
    }

    // ---------------- helpers ----------------

    private sealed record Placed(OrderDto Order, string PaymentId, Customer Customer)
    {
        public string Number => Order.Number;
        public decimal Total => Order.Total;
    }

    private async Task<(string Sku, Placed Order)> PaidOrder(int onHand = 10, int quantity = 1)
    {
        var sku = await Stocked(onHand);
        var me = await NewCustomer();
        await me.Add(sku, quantity);
        var order = await me.PlaceOk((await me.Quote()).Total);
        var paymentId = (await Load(order.Number)).PaymentId!;
        return (sku, new Placed(order, paymentId, me));
    }

    private async Task<Customer> Admin()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new { email = ApiFactory.AdminEmail, password = ApiFactory.AdminPassword });
        return new Customer(_client, (await res.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken);
    }

    private async Task<Order> Load(string number)
    {
        using var scope = Api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StoreDbContext>();
        return await db.Orders.AsNoTracking().Include(o => o.Events).SingleAsync(o => o.Number == number);
    }

    private async Task<bool> Saved(string eventId)
    {
        using var scope = Api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<StoreDbContext>().StripeEvents.AnyAsync(e => e.Id == eventId);
    }

    private async Task<UnmatchedPayment?> Unmatched(string intentId)
    {
        using var scope = Api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<StoreDbContext>().UnmatchedPayments.AsNoTracking()
            .SingleOrDefaultAsync(u => u.PaymentIntentId == intentId);
    }

    private static long Cents(decimal amount) => (long)(amount * 100m);

    private static string Refunded(Placed order, string refundId = "re_test") => Refunded(order, out _, refundId);

    private static string Refunded(Placed order, out string eventId, string refundId = "re_test") =>
        Event("charge.refunded", Charge(order.PaymentId, Cents(order.Total), Cents(order.Total), refundId), out eventId);

    private static object Charge(string paymentIntentId, long amount, long refunded, string refundId = "re_test") => new
    {
        id = "ch_" + Guid.NewGuid().ToString("N")[..12],
        @object = "charge",
        payment_intent = paymentIntentId,
        amount,
        amount_refunded = refunded,
        currency = "usd",
        refunded = refunded == amount,
        refunds = new { @object = "list", data = new[] { new { id = refundId, @object = "refund" } } },
    };

    private static object Dispute(string paymentIntentId, string status) => new
    {
        id = "du_" + paymentIntentId,
        @object = "dispute",
        payment_intent = paymentIntentId,
        amount = 1000,
        currency = "usd",
        reason = "fraudulent",
        status,
    };

    private static object Intent(string id, long amount, bool ours) => new
    {
        id,
        @object = "payment_intent",
        amount,
        currency = "usd",
        status = "succeeded",
        created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        metadata = ours ? new Dictionary<string, string> { ["customer"] = "someone" } : new Dictionary<string, string>(),
    };

    private static string Event(string type, object data, DateTimeOffset? created = null) => Event(type, data, out _, created);

    /// <summary>An event as Stripe sends it: the changed object under data.object.</summary>
    private static string Event(string type, object data, out string id, DateTimeOffset? created = null)
    {
        id = "evt_" + Guid.NewGuid().ToString("N");
        return JsonSerializer.Serialize(new
        {
            id,
            @object = "event",
            api_version = "2025-09-30.clover",
            created = (created ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(),
            livemode = false,
            pending_webhooks = 1,
            type,
            data = new { @object = data },
        });
    }

    /// <summary>
    /// Stripe's scheme: "t={unix time},v1={hex HMAC-SHA256 of "{t}.{body}" keyed with the endpoint secret}".
    /// The timestamp is inside what's signed, so an old request can't be replayed with a new time.
    /// </summary>
    private static string Sign(string json, string secret, DateTimeOffset at)
    {
        var t = at.ToUnixTimeSeconds();
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{json}"));
        return $"t={t},v1={Convert.ToHexStringLower(mac)}";
    }

    /// <summary>The signature is a request header, not a content header: HttpClient refuses it on StringContent.</summary>
    private static HttpRequestMessage Request(string json, string header)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("Stripe-Signature", header);
        return req;
    }

    private Task<HttpResponseMessage> Post(string json, string? secret = null, string? header = null, HttpClient? client = null) =>
        (client ?? _client).SendAsync(Request(json, header ?? Sign(json, secret ?? ApiFactory.WebhookSecret, DateTimeOffset.UtcNow)));

    private async Task PostOk(string json)
    {
        var res = await Post(json);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }
}
