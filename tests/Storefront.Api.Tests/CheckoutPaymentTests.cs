using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;
using Storefront.Api.Orders;
using Storefront.Api.Payments;

namespace Storefront.Api.Tests;

/// <summary>Paying at checkout through HTTP: which form the page shows, 3-D Secure, and Stripe being down. Spec: stripe.md.</summary>
[Collection("api")]
public class CheckoutPaymentTests(ApiFactory api) : OrderTestBase(api)
{
    // ---- rule 3: payment config ----

    [Fact]
    public async Task Without_stripe_keys_the_page_gets_the_fake_provider()
    {
        var config = await _client.GetFromJsonAsync<PaymentConfigDto>("/api/checkout/payment-config"); // no sign-in needed

        Assert.Equal(new PaymentConfigDto("fake", null, TestMode: true), config);
    }

    [Fact]
    public async Task With_stripe_the_page_gets_the_publishable_key_and_never_the_secret_one()
    {
        await using var stripe = WithStripe(apiBase: "http://127.0.0.1:9");

        var raw = await Client(stripe).GetStringAsync("/api/checkout/payment-config");

        Assert.Equal(new PaymentConfigDto("stripe", "pk_test_storefront", TestMode: true), JsonSerializer.Deserialize<PaymentConfigDto>(raw, Json));
        Assert.DoesNotContain("sk_", raw);
    }

    // ---- rule 2: fail at startup, not at checkout ----

    [Fact]
    public void Stripe_without_keys_stops_the_api_at_startup()
    {
        using var broken = Api.WithWebHostBuilder(b => b.UseSetting("Payments:Provider", "Stripe"));

        var e = Assert.ThrowsAny<Exception>(() => broken.CreateClient());

        var validation = Assert.IsType<OptionsValidationException>(e is AggregateException a ? a.InnerException : e);
        Assert.Contains(validation.Failures, f => f.Contains("SecretKey"));
    }

    // ---- rule 1: no card data ----

    [Fact]
    public async Task Card_numbers_are_refused_even_next_to_a_payment_method()
    {
        var me = await NewCustomer();

        var res = await me.Place(25m, payment: new { paymentMethodId = FakePaymentGateway.Visa, number = "4242424242424242", cvc = "123" });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(FakePaymentGateway.Visa, "pi_123")]
    public async Task Exactly_one_of_payment_method_and_payment_intent_is_sent(string? paymentMethodId, string? paymentIntentId)
    {
        var me = await NewCustomer();

        var res = await me.Place(25m, payment: new { paymentMethodId, paymentIntentId });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Payment.PaymentMethodId", (await res.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>())!.Errors.Keys);
    }

    // ---- rule 6: 3-D Secure ----

    [Fact]
    public async Task With_3d_secure_nothing_is_kept_until_the_bank_says_yes_then_the_same_payment_finishes_the_order()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 2);
        var key = Guid.NewGuid().ToString();

        var first = await me.Place(45m, payment: Pay(FakePaymentGateway.AuthenticationRequired), key: key);

        Assert.Equal(HttpStatusCode.PaymentRequired, first.StatusCode);
        var action = (await first.Content.ReadFromJsonAsync<JsonElement>()).Deserialize<ActionNeeded>(Json)!;
        Assert.True(action.RequiresAction);
        Assert.StartsWith(FakePaymentGateway.IntentPrefix, action.PaymentIntentId);
        Assert.False(string.IsNullOrEmpty(action.ClientSecret));
        Assert.Equal((10, 0), await Stock(sku)); // nothing reserved while the shopper is with their bank
        Assert.Equal(2, (await me.Quote()).Cart.ItemCount);
        Assert.Equal(0, (await me.Get<PagedResult<OrderSummaryDto>>("/api/orders")).TotalCount);

        // the page showed the challenge, the bank said yes: place the order again with the same payment
        var second = await me.Place(45m, payment: new { paymentIntentId = action.PaymentIntentId }, key: key);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(OrderStatus.Paid, (await second.Content.ReadFromJsonAsync<OrderDto>(Json))!.Status);
        Assert.Equal((10, 2), await Stock(sku));
        Assert.Single(Gateway.Charges, c => c.Source == new PaymentSource.Intent(action.PaymentIntentId));
    }

    [Fact]
    public async Task A_payment_waiting_for_3d_secure_cant_pay_for_someone_elses_order()
    {
        var sku = await Stocked(10);
        var ana = await NewCustomer();
        await ana.Add(sku, 1);
        var action = (await (await ana.Place(25m, payment: Pay(FakePaymentGateway.AuthenticationRequired))).Content.ReadFromJsonAsync<ActionNeeded>(Json))!;
        var bob = await NewCustomer();
        await bob.Add(sku, 1);

        var res = await bob.Place(25m, payment: new { paymentIntentId = action.PaymentIntentId });

        Assert.Equal(HttpStatusCode.PaymentRequired, res.StatusCode);
        Assert.Equal((10, 0), await Stock(sku));
    }

    // ---- rule 10: Stripe down ----

    [Fact]
    public async Task Stripe_unreachable_is_a_503_and_nothing_is_reserved()
    {
        var sku = await Stocked(10);
        var me = await NewCustomer();
        await me.Add(sku, 1);
        await using var stripe = WithStripe(apiBase: "http://127.0.0.1:9"); // nothing listens on port 9

        var res = await me.On(Client(stripe)).Place(25m);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.StartsWith("Payments are unavailable", await Title(res));
        Assert.Equal((10, 0), await Stock(sku));
        Assert.Equal(1, (await me.Quote()).Cart.ItemCount);
    }

    private record ActionNeeded(bool RequiresAction, string PaymentIntentId, string ClientSecret);

    /// <summary>The same API (same database, same sign-in keys) with Stripe switched on.</summary>
    private WebApplicationFactory<Program> WithStripe(string apiBase) => Api.WithWebHostBuilder(b =>
    {
        b.UseSetting("Payments:Provider", "Stripe");
        b.UseSetting("Payments:Stripe:SecretKey", "sk_test_storefront");
        b.UseSetting("Payments:Stripe:PublishableKey", "pk_test_storefront");
        b.UseSetting("Payments:Stripe:ApiBase", apiBase);
        b.UseSetting("Payments:Stripe:TimeoutSeconds", "5");
    });

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
}
