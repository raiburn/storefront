using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Storefront.Api.Accounts;

namespace Storefront.Api.Tests;

/// <summary>
/// Rate limits. The shared factory sets them sky-high; each test here starts a host with low limits, and its own
/// limiter (each host has its own counters), so the tests don't eat each other's allowance.
/// The TestServer has no client IP, so every request here is the same "unknown" address.
/// </summary>
[Collection("api")]
public class RateLimitTests(ApiFactory api) : OrderTestBase(api)
{
    private WebApplicationFactory<Program> Host(int auth = 100_000, int orders = 100_000) => Api.WithWebHostBuilder(b => b
        .UseSetting("RateLimits:AuthPerMinute", auth.ToString())
        .UseSetting("RateLimits:OrdersPerMinute", orders.ToString()));

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });

    [Fact]
    public async Task Sign_in_is_refused_after_the_limit_with_a_429_and_Retry_After()
    {
        using var host = Host(auth: 3);
        var client = Client(host);
        var wrong = new { email = "nobody@example.com", password = "wrong-password" };

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/login", wrong)).StatusCode);

        var refused = await client.PostAsJsonAsync("/api/auth/login", wrong);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var retryAfter = int.Parse(refused.Headers.GetValues("Retry-After").Single());
        Assert.InRange(retryAfter, 1, 60);
        var problem = await refused.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(429, problem!.Status);
        Assert.Equal($"Too many attempts. Try again in {retryAfter} seconds.", problem.Title);
    }

    [Fact]
    public async Task Sign_up_and_sign_in_share_one_allowance()
    {
        using var host = Host(auth: 2);
        var client = Client(host);

        await client.PostAsJsonAsync("/api/auth/register", new { email = $"rl-{Guid.NewGuid():N}@example.com", password = "correct-horse", displayName = "R" });
        await client.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = "x" });

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = "x" })).StatusCode);
    }

    /// <summary>
    /// Found in the phone-width browser check: every page load restores the session with a refresh, so limiting it
    /// signed people out after ten page loads a minute (or ten across one office's shared IP).
    /// </summary>
    [Fact]
    public async Task Refresh_is_never_limited_because_every_page_load_calls_it()
    {
        using var host = Host(auth: 1);
        var client = Client(host);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/refresh", null)).StatusCode); // no cookie: 401, never 429
    }

    [Fact]
    public async Task Other_endpoints_arent_limited()
    {
        using var host = Host(auth: 1);
        var client = Client(host);
        await client.PostAsJsonAsync("/api/auth/login", new { email = "a@example.com", password = "x" });

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/categories")).StatusCode);
    }

    [Fact]
    public async Task Placing_orders_is_limited_per_customer()
    {
        using var host = Host(orders: 2);
        var client = Client(host);
        var sku = await Stocked(10);
        var ana = (await NewCustomer()).On(client);
        var luis = (await NewCustomer()).On(client);
        await ana.Add(sku, 1);
        await luis.Add(sku, 1);
        var total = (await ana.Quote()).Total;

        // declined payments still count: card testing is exactly a run of declines
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.PaymentRequired, (await ana.Place(total, Pay("pm_card_chargeDeclined"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ana.Place(total, Pay("pm_card_chargeDeclined"))).StatusCode);

        // another customer from the same address has their own allowance
        Assert.Equal(HttpStatusCode.PaymentRequired, (await luis.Place(total, Pay("pm_card_chargeDeclined"))).StatusCode);
    }

    [Fact]
    public async Task The_Stripe_webhook_is_never_limited()
    {
        using var host = Host(auth: 1, orders: 1);
        var client = Client(host);

        for (var i = 0; i < 5; i++)
        {
            var res = await client.PostAsync("/api/stripe/webhook", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode); // no signature: refused by the endpoint, never by a limiter
        }
    }
}
