using System.Net;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Storefront.Api.Payments;

namespace Storefront.Api.Tests;

/// <summary>
/// stripe-mock: Stripe's own mock server, in Docker. It checks every request against Stripe's published API (a
/// parameter Stripe doesn't accept is a 400), and answers with realistic objects. It doesn't decline cards or ask
/// for 3-D Secure, so those answers are tested below with canned responses instead. No keys, no network.
/// </summary>
public class StripeMock : IAsyncLifetime
{
    private readonly IContainer _container = new ContainerBuilder("stripe/stripe-mock:v0.207.0")
        .WithPortBinding(12111, assignRandomHostPort: true)
        // ready when it answers; without a key it says 401
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(12111).ForPath("/v1/balance").ForStatusCode(HttpStatusCode.Unauthorized)))
        .Build();

    public string ApiBase => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(12111)}";

    public Task InitializeAsync() => _container.StartAsync();
    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

public class StripeGatewayTests(StripeMock mock) : IClassFixture<StripeMock>
{
    private const string TestKeys = "sk_test_123";

    // ---- against stripe-mock: are our requests ones Stripe accepts? ----

    [Fact]
    public async Task Charging_a_card_creates_and_confirms_one_payment_in_cents_with_our_idempotency_key()
    {
        var (gateway, sent) = Gateway(mock.ApiBase);

        // stripe-mock always answers "requires_payment_method", which for a confirmed payment means declined
        var result = await gateway.ChargeAsync(new ChargeRequest(45.5m, "USD", new PaymentSource.Method("pm_card_visa"), "k1", "Storefront order SF-1", "ana"), default);

        Assert.IsType<ChargeResult.Declined>(result);
        var create = Assert.Single(sent);
        Assert.Equal("/v1/payment_intents", create.Path);
        Assert.Equal("k1", create.IdempotencyKey);
        Assert.Equal("4550", create.Form["amount"]);
        Assert.Equal("usd", create.Form["currency"]);
        Assert.Equal("pm_card_visa", create.Form["payment_method"]);
        Assert.Equal("true", create.Form["confirm"]);
        Assert.Equal("manual", create.Form["confirmation_method"]);
        // real Stripe rejects automatic_payment_methods next to confirmation_method=manual; stripe-mock doesn't, so we check
        Assert.DoesNotContain(create.Form.Keys, k => k.StartsWith("automatic_payment_methods", StringComparison.Ordinal));
        Assert.Equal("card", create.Form["allowed_payment_method_types[0]"]);
        Assert.Equal("ana", create.Form["metadata[customer]"]);
    }

    [Fact]
    public async Task A_refund_is_for_the_whole_payment_with_one_key_per_payment()
    {
        var (gateway, sent) = Gateway(mock.ApiBase);

        var refundId = await gateway.RefundAsync("pi_123", default);

        Assert.StartsWith("re_", refundId);
        var refund = Assert.Single(sent);
        Assert.Equal("/v1/refunds", refund.Path);
        Assert.Equal("pi_123", refund.Form["payment_intent"]);
        Assert.Equal("refund:pi_123", refund.IdempotencyKey);
    }

    [Fact]
    public async Task A_payment_that_isnt_waiting_for_us_is_never_confirmed()
    {
        var (gateway, sent) = Gateway(mock.ApiBase);

        var result = await gateway.ChargeAsync(new ChargeRequest(10.99m, "USD", new PaymentSource.Intent("pi_123"), "k2", "x", "ana"), default);

        Assert.IsType<ChargeResult.Declined>(result);
        Assert.Equal(["GET /v1/payment_intents/pi_123"], sent.Select(r => $"{r.Method} {r.Path}"));
    }

    // ---- canned answers: what Stripe's replies mean for the order ----

    [Fact]
    public async Task A_card_error_is_a_decline_with_stripes_message()
    {
        var (gateway, _) = Gateway(Canned(HttpStatusCode.PaymentRequired,
            """{"error":{"type":"card_error","code":"card_declined","decline_code":"insufficient_funds","message":"Your card has insufficient funds."}}"""));

        var result = await gateway.ChargeAsync(Charge(), default);

        Assert.Equal(new ChargeResult.Declined("Your card has insufficient funds."), result);
    }

    [Fact]
    public async Task Bank_authentication_comes_back_with_the_client_secret_for_the_page()
    {
        var (gateway, _) = Gateway(Canned(HttpStatusCode.OK, Intent("requires_action")));

        var result = await gateway.ChargeAsync(Charge(), default);

        Assert.Equal(new ChargeResult.NeedsAction("pi_abc", "pi_abc_secret_xyz"), result);
    }

    [Fact]
    public async Task A_succeeded_payment_is_approved_with_its_id()
    {
        var (gateway, _) = Gateway(Canned(HttpStatusCode.OK, Intent("succeeded")));

        Assert.Equal(new ChargeResult.Approved("pi_abc"), await gateway.ChargeAsync(Charge(), default));
    }

    [Theory]
    [InlineData("ana", 1000, "requires_confirmation", true)]
    [InlineData("bob", 1000, "requires_confirmation", false)] // someone else's payment
    [InlineData("ana", 999, "requires_confirmation", false)] // the cart changed
    [InlineData("ana", 1000, "succeeded", false)] // already used for an order
    public async Task After_3d_secure_only_the_customers_own_waiting_payment_for_this_amount_is_confirmed(string customer, long amount, string status, bool confirms)
    {
        var (gateway, sent) = Gateway(Canned(HttpStatusCode.OK, Intent(status, customer, amount), then: Intent("succeeded")));

        var result = await gateway.ChargeAsync(new ChargeRequest(10m, "USD", new PaymentSource.Intent("pi_abc"), "k", "x", "ana"), default);

        Assert.Equal(confirms, result is ChargeResult.Approved);
        Assert.Equal(confirms, sent.Any(r => r.Path == "/v1/payment_intents/pi_abc/confirm"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Stripe_failing_is_payments_unavailable(HttpStatusCode status)
    {
        var (gateway, _) = Gateway(Canned(status, """{"error":{"type":"api_error","message":"Something went wrong."}}"""));

        var e = await Assert.ThrowsAsync<PaymentUnavailableException>(() => gateway.ChargeAsync(Charge(), default));
        Assert.Equal(503, e.Status);
    }

    [Fact]
    public async Task Stripe_unreachable_is_payments_unavailable() =>
        await Assert.ThrowsAsync<PaymentUnavailableException>(() => Gateway("http://127.0.0.1:9").Gateway.RefundAsync("pi_1", default));

    [Theory]
    [InlineData("45.5", 4550)]
    [InlineData("0.01", 1)]
    [InlineData("1000000", 100_000_000)]
    public void Amounts_go_to_stripe_in_cents(string amount, long cents) =>
        Assert.Equal(cents, StripePaymentGateway.ToMinorUnits(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("0.005")]
    public void A_fraction_of_a_cent_or_nothing_is_never_charged(string amount) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => StripePaymentGateway.ToMinorUnits(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("sk_test_1", "pi_1", "https://dashboard.stripe.com/test/payments/pi_1")]
    [InlineData("sk_live_1", "pi_1", "https://dashboard.stripe.com/payments/pi_1")]
    [InlineData("sk_test_1", "du_1", "https://dashboard.stripe.com/test/disputes/du_1")]
    [InlineData("sk_test_1", "fake_ch_1", null)]
    public void Admins_get_a_link_to_the_payment_in_stripes_dashboard(string secretKey, string paymentId, string? url) =>
        Assert.Equal(url, new StripePaymentGateway(new HttpClient(), Settings(secretKey)).DashboardUrl(paymentId));

    // ---- the configuration check ----

    [Theory]
    [InlineData("Fake", null, null, true)]
    [InlineData("Stripe", "sk_test_1", "pk_test_1", true)]
    [InlineData("Stripe", null, "pk_test_1", false)]
    [InlineData("Stripe", "sk_test_1", null, false)]
    [InlineData("Stripe", "pk_test_1", "sk_test_1", false)] // swapped
    [InlineData("Stripe", "sk_test_1", "pk_live_1", false)] // mixed modes
    public void Stripe_needs_both_keys_from_the_same_mode(string provider, string? secretKey, string? publishableKey, bool valid)
    {
        var options = new PaymentsOptions { Provider = Enum.Parse<PaymentProvider>(provider), Stripe = new() { SecretKey = secretKey, PublishableKey = publishableKey } };
        Assert.Equal(valid, new PaymentsOptionsValidator().Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("Fake", null, true)] // no secret: webhooks are off, which is allowed
    [InlineData("Fake", "whsec_1", true)]
    [InlineData("Stripe", "whsec_1", true)]
    [InlineData("Fake", "sk_test_1", false)] // the API key pasted in the wrong place
    [InlineData("Stripe", "we_1", false)] // the endpoint's id, not its secret
    public void A_webhook_secret_must_be_a_signing_secret(string provider, string? webhookSecret, bool valid)
    {
        var options = new PaymentsOptions
        {
            Provider = Enum.Parse<PaymentProvider>(provider),
            Stripe = new() { SecretKey = "sk_test_1", PublishableKey = "pk_test_1", WebhookSecret = webhookSecret },
        };
        Assert.Equal(valid, new PaymentsOptionsValidator().Validate(null, options).Succeeded);
    }

    // ---- helpers ----

    private record Sent(string Method, string Path, string? IdempotencyKey, Dictionary<string, string> Form);

    private static ChargeRequest Charge() => new(10m, "USD", new PaymentSource.Method("pm_card_visa"), "k", "x", "ana");

    private static IOptions<PaymentsOptions> Settings(string secretKey = TestKeys, string? apiBase = null) =>
        Options.Create(new PaymentsOptions { Provider = PaymentProvider.Stripe, Stripe = new() { SecretKey = secretKey, PublishableKey = "pk_test_1", ApiBase = apiBase } });

    private static (StripePaymentGateway Gateway, List<Sent> Sent) Gateway(string apiBase) => Gateway(new HttpClientHandler(), apiBase);

    private static (StripePaymentGateway Gateway, List<Sent> Sent) Gateway(HttpMessageHandler inner, string apiBase = "https://api.stripe.test")
    {
        var sent = new List<Sent>();
        var http = new HttpClient(new Recorder(inner, sent)) { Timeout = TimeSpan.FromSeconds(10) };
        return (new StripePaymentGateway(http, Settings(apiBase: apiBase)), sent);
    }

    private static string Intent(string status, string customer = "ana", long amount = 1000) =>
        $$$"""{"id":"pi_abc","object":"payment_intent","status":"{{{status}}}","amount":{{{amount}}},"currency":"usd","client_secret":"pi_abc_secret_xyz","metadata":{"customer":"{{{customer}}}"}}""";

    /// <summary>Answers the first request with this, and any later one with <paramref name="then"/>.</summary>
    private static HttpMessageHandler Canned(HttpStatusCode status, string json, string? then = null) => new Answer((n) =>
        new HttpResponseMessage(n == 0 || then is null ? status : HttpStatusCode.OK) { Content = new StringContent(n == 0 || then is null ? json : then, Encoding.UTF8, "application/json") });

    private sealed class Answer(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private int _count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(_count++));
    }

    /// <summary>Writes down every request the SDK sends: what Stripe would receive.</summary>
    private sealed class Recorder(HttpMessageHandler inner, List<Sent> sent) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            sent.Add(new Sent(request.Method.Method, request.RequestUri!.AbsolutePath,
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
                QueryHelpers.ParseQuery(body).ToDictionary(p => p.Key, p => p.Value.ToString())));
            return await base.SendAsync(request, ct);
        }
    }
}
