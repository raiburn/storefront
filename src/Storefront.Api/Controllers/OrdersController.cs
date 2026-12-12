using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Microsoft.Extensions.Options;
using Storefront.Api.Orders;
using Storefront.Api.Payments;

namespace Storefront.Api.Controllers;

/// <summary>Checkout needs a signed-in customer: a guest's cart merges into their account when they sign in.</summary>
[ApiController]
[Route("api/checkout")]
[Authorize]
public class CheckoutController(OrderService orders, IOptions<PaymentsOptions> payments) : ControllerBase
{
    /// <summary>Which payment form to show. Public: it holds only the publishable key, made to be seen by browsers.</summary>
    [HttpGet("payment-config")]
    [AllowAnonymous]
    public PaymentConfigDto PaymentConfig() => payments.Value switch
    {
        { Provider: PaymentProvider.Stripe, Stripe: var s } => new PaymentConfigDto("stripe", s.PublishableKey, s.IsTestMode),
        _ => new PaymentConfigDto("fake", null, TestMode: true),
    };

    [HttpGet("quote")]
    public Task<CheckoutQuoteDto> Quote(CancellationToken ct) => orders.QuoteAsync(User.Id(), ct);
}

/// <summary>A customer's own orders. Every action is scoped to the signed-in user.</summary>
[ApiController]
[Route("api/orders")]
[Authorize]
public class OrdersController(OrderService orders) : ControllerBase
{
    /// <summary>201 with a Location header for a new order; 200 with the same order when the key was used before.</summary>
    [HttpPost]
    [EnableRateLimiting(RateLimits.Orders)]
    public async Task<ActionResult<OrderDto>> Place(
        [FromHeader(Name = OrderService.IdempotencyHeader)] string? idempotencyKey, PlaceOrderRequest req, CancellationToken ct)
    {
        var (order, created) = await orders.PlaceAsync(User.Id(), idempotencyKey, req, ct);
        return created ? CreatedAtAction(nameof(Get), new { number = order.Number }, order) : Ok(order);
    }

    [HttpGet]
    public Task<PagedResult<OrderSummaryDto>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default) =>
        orders.ListAsync(User.Id(), page, pageSize, ct);

    [HttpGet("{number}")]
    public Task<OrderDto> Get(string number, CancellationToken ct) => orders.GetAsync(User.Id(), number, ct);

    [HttpPost("{number}/cancel")]
    public Task<OrderDto> Cancel(string number, CancellationToken ct) => orders.CancelAsync(User.Id(), number, ct);
}
