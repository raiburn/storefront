using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;
using Storefront.Api.Orders;

namespace Storefront.Api.Controllers;

/// <summary>Every customer's orders, for the store. The Admin role is checked once, for the whole class.</summary>
[ApiController]
[Route("api/admin/orders")]
[Authorize(Roles = AppRoles.Admin)]
public class AdminOrdersController(OrderService orders) : ControllerBase
{
    /// <summary>?status=paid binds to the enum without regard to case; ?status=lost is a 400 before this runs.</summary>
    [HttpGet]
    public Task<PagedResult<AdminOrderSummaryDto>> List(OrderStatus? status, string? q, CancellationToken ct, int page = 1, int pageSize = 20) =>
        orders.AdminListAsync(status, q, page, pageSize, ct);

    [HttpGet("{number}")]
    public Task<AdminOrderDto> Get(string number, CancellationToken ct) => orders.AdminGetAsync(number, ct);

    /// <summary>The body is optional: EmptyBodyBehavior.Allow lets a POST with no body bind req to null instead of a 400.</summary>
    [HttpPost("{number}/ship")]
    public Task<AdminOrderDto> Ship(string number, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ShipOrderRequest? req, CancellationToken ct) =>
        orders.ShipAsync(User.Id(), number, req, ct);

    [HttpPost("{number}/cancel")]
    public Task<AdminOrderDto> Cancel(string number, AdminCancelRequest req, CancellationToken ct) =>
        orders.AdminCancelAsync(User.Id(), number, req.Reason, ct);
}
