using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Storefront.Api.Carts;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;
using Storefront.Api.Payments;

namespace Storefront.Api.Orders;

public class OrderException(int status, string message, IDictionary<string, string[]>? errors = null)
    : AppException(status, message, errors);

/// <summary>
/// The bank wants 3-D Secure. A 402 like a decline (nothing was kept), plus what the page needs to show the
/// challenge; afterwards it places the order again with the PaymentIntentId.
/// </summary>
public class PaymentActionRequiredException(string paymentIntentId, string clientSecret)
    : OrderException(StatusCodes.Status402PaymentRequired, "Your bank needs you to confirm this payment.")
{
    public override IReadOnlyDictionary<string, object?> Extensions => new Dictionary<string, object?>
    {
        ["requiresAction"] = true,
        ["paymentIntentId"] = paymentIntentId,
        ["clientSecret"] = clientSecret,
    };
}

/// <summary>
/// Turns a customer's cart into a paid order (reserving its stock in the fulfillment almacén), lists their
/// orders and cancels one that hasn't shipped. Admins list everyone's orders, ship them and cancel for the store.
/// </summary>
public class OrderService(StoreDbContext db, CartService carts, IPaymentGateway payments, IOptions<CheckoutOptions> options, TimeProvider clock)
{
    public const int MaxIdempotencyKeyLength = 64;
    public const int MaxPageSize = 50;
    public const string IdempotencyHeader = "Idempotency-Key";

    private CheckoutOptions Options => options.Value;

    // ---------------- checkout ----------------

    public async Task<CheckoutQuoteDto> QuoteAsync(string userId, CancellationToken ct)
    {
        var cart = await carts.GetAsync(new CartOwner(userId, null), ct);
        var shipping = Options.ShippingFor(cart.Subtotal);
        return new CheckoutQuoteDto(cart, cart.Subtotal, shipping, cart.Subtotal + shipping, Options.Currency, Options.FreeShippingFrom,
            CanPlaceOrder: cart.Items.Count > 0 && !cart.HasProblems);
    }

    /// <summary>
    /// Places the order. All or nothing: reserve every line, save the order, charge, empty the cart, commit.
    /// Returns Created = false when this Idempotency-Key already made an order (that order comes back, nothing is charged).
    /// </summary>
    public async Task<(OrderDto Order, bool Created)> PlaceAsync(string userId, string? idempotencyKey, PlaceOrderRequest req, CancellationToken ct)
    {
        var key = idempotencyKey?.Trim() ?? "";
        if (key.Length is 0 or > MaxIdempotencyKeyLength)
            throw new OrderException(StatusCodes.Status400BadRequest, "One or more validation errors occurred.",
                new Dictionary<string, string[]> { [IdempotencyHeader] = [$"Send an {IdempotencyHeader} header of 1 to {MaxIdempotencyKeyLength} characters."] });

        if (await NumberForKeyAsync(userId, key, ct) is { } done) return (await GetAsync(userId, done, ct), false);

        var quote = await QuoteAsync(userId, ct);
        if (quote.Cart.Items.Count == 0) throw Conflict("Your cart is empty.");
        if (quote.Cart.HasProblems)
            throw Conflict($"Some items in your cart need attention first: {string.Join(", ", quote.Cart.Items.Where(l => l.Problem is not null).Select(l => l.Sku))}.");
        if (quote.Total != req.ExpectedTotal)
            throw Conflict($"The total changed to {Money(quote.Total)}. Check your order and place it again.");

        var warehouseId = await db.Warehouses.Where(w => w.IsFulfillment && w.IsActive).Select(w => (int?)w.Id).SingleOrDefaultAsync(ct)
            ?? throw Conflict("Online orders are paused right now. Try again later.");
        var skus = quote.Cart.Items.Select(l => l.Sku).ToList();
        var variantIds = await db.ProductVariants.Where(v => skus.Contains(v.Sku)).ToDictionaryAsync(v => v.Sku, v => v.Id, ct);

        string? number = null;
        var duplicate = false;
        var attempt = 0;
        // EnableRetryOnFailure only allows our own transaction inside the execution strategy, which may run the
        // lambda again after a transient error: so everything in it starts from scratch.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            attempt++;
            db.ChangeTracker.Clear();
            string? chargedId = null;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                // 1. reserve: one conditional UPDATE per line. It only matches while enough is available, so two
                //    shoppers racing for the last unit can't both get it: the second UPDATE changes 0 rows.
                foreach (var line in quote.Cart.Items)
                {
                    var (variantId, quantity) = (variantIds[line.Sku], line.Quantity);
                    var reserved = await db.InventoryLevels
                        .Where(l => l.WarehouseId == warehouseId && l.VariantId == variantId && l.OnHand - l.Reserved >= quantity)
                        .ExecuteUpdateAsync(s => s.SetProperty(l => l.Reserved, l => l.Reserved + quantity), ct);
                    if (reserved == 0) throw Conflict($"{line.Sku} sold out while you were checking out. Check your cart.");
                }

                // 2. the order, with a copy of what was bought
                var now = clock.GetUtcNow().UtcDateTime;
                var order = new Order
                {
                    UserId = userId,
                    WarehouseId = warehouseId,
                    Currency = quote.Currency,
                    Subtotal = quote.Subtotal,
                    ShippingCost = quote.ShippingCost,
                    Total = quote.Total,
                    Address = ToEntity(req.Address),
                    IdempotencyKey = key,
                    PlacedAt = now,
                    Lines = quote.Cart.Items.Select((l, i) => new OrderLine
                    {
                        LineNumber = i + 1,
                        VariantId = variantIds[l.Sku],
                        Sku = l.Sku,
                        ProductName = l.ProductName,
                        VariantName = l.VariantName,
                        UnitPrice = l.UnitPrice,
                        Quantity = l.Quantity,
                        LineTotal = l.LineTotal,
                    }).ToList(),
                    Events = [new OrderEvent { Status = OrderStatus.Paid, At = now, Note = "Order placed and paid." }],
                };
                db.Orders.Add(order);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException e) when (IsUniqueViolation(e))
                {
                    duplicate = true; // the same key won a moment ago in another request; ours rolls back
                    return;
                }

                // 3. charge. Declined, 3-D Secure needed or the provider down: throwing rolls back the reservation and the order.
                PaymentSource source = req.Payment.PaymentIntentId is { } intentId
                    ? new PaymentSource.Intent(intentId)
                    : new PaymentSource.Method(req.Payment.PaymentMethodId!);
                // the key names the step, so "create" and the later "confirm" of a 3-D Secure payment never share one
                var step = source is PaymentSource.Intent ? "confirm" : "charge";
                var charge = await payments.ChargeAsync(new ChargeRequest(order.Total, order.Currency, source,
                    $"{userId}:{key}:{attempt}:{step}", $"Storefront order {order.Number}", userId), ct);
                switch (charge)
                {
                    case ChargeResult.Approved approved:
                        chargedId = order.PaymentId = approved.PaymentId;
                        break;
                    case ChargeResult.Declined declined:
                        throw new OrderException(StatusCodes.Status402PaymentRequired, declined.Reason);
                    case ChargeResult.NeedsAction action:
                        throw new PaymentActionRequiredException(action.PaymentIntentId, action.ClientSecret);
                }

                // 4. empty the cart, save, commit
                await db.CartItems.Where(i => i.Cart.UserId == userId).ExecuteDeleteAsync(ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                number = order.Number;
            }
            catch when (chargedId is not null && number is null)
            {
                // charged, but the order didn't commit: give the money back (a compensating action), then fail
                await payments.RefundAsync(chargedId, CancellationToken.None);
                throw;
            }
        });

        if (duplicate) return (await GetAsync(userId, (await NumberForKeyAsync(userId, key, ct))!, ct), false);
        return (await GetAsync(userId, number!, ct), true);
    }

    // ---------------- orders ----------------

    public async Task<PagedResult<OrderSummaryDto>> ListAsync(string userId, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var mine = db.Orders.Where(o => o.UserId == userId);
        var items = await mine
            .OrderByDescending(o => o.PlacedAt).ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new OrderSummaryDto(o.Number, o.Status, o.PlacedAt, o.Lines.Sum(l => l.Quantity), o.Total, o.Currency))
            .ToListAsync(ct);
        return new PagedResult<OrderSummaryDto>(items, page, pageSize, await mine.CountAsync(ct));
    }

    /// <summary>Someone else's order is a 404 like a missing one, so order numbers can't be probed.</summary>
    public async Task<OrderDto> GetAsync(string userId, string number, CancellationToken ct) =>
        ToDto(await LoadAsync(number, userId, ct));

    /// <summary>A customer cancels their own paid order.</summary>
    public async Task<OrderDto> CancelAsync(string userId, string number, CancellationToken ct)
    {
        await CancelCoreAsync(number, ownerId: userId, byId: null, "Cancelled by the customer. Payment refunded.", ct);
        return await GetAsync(userId, number, ct);
    }

    // ---------------- admin ----------------

    /// <summary>
    /// Every customer's orders. The filters are added to the query one by one; nothing runs until CountAsync and
    /// ToListAsync, so it is still one SQL query each, with only the WHERE clauses that were asked for.
    /// </summary>
    public async Task<PagedResult<AdminOrderSummaryDto>> AdminListAsync(OrderStatus? status, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        IQueryable<Order> orders = db.Orders;
        if (status is not null) orders = orders.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            // SQL Server's default collation compares without case, so "ANA@" finds "ana@"
            orders = orders.Where(o => o.Number.Contains(text) || o.User.Email!.Contains(text));
        }

        var items = await orders
            .OrderByDescending(o => o.PlacedAt).ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new AdminOrderSummaryDto(o.Number, o.Status, o.PlacedAt, o.User.Email!, o.Lines.Sum(l => l.Quantity), o.Total, o.Currency,
                o.DisputeStatus, o.DisputeStatus != null && !Disputes.Closed.Contains(o.DisputeStatus)))
            .ToListAsync(ct);
        return new PagedResult<AdminOrderSummaryDto>(items, page, pageSize, await orders.CountAsync(ct));
    }

    public async Task<AdminOrderDto> AdminGetAsync(string number, CancellationToken ct)
    {
        var o = await LoadAsync(number, ownerId: null, ct);
        var disputeOpen = Disputes.IsOpen(o.DisputeStatus);
        return new AdminOrderDto(ToDto(o), o.User.Email!, o.Warehouse.Code, o.PaymentId,
            o.PaymentId is null ? null : payments.DashboardUrl(o.PaymentId), o.RefundId,
            CanShip: o.Status == OrderStatus.Paid && !disputeOpen,
            o.DisputeId, o.DisputeStatus, disputeOpen, o.DisputeId is null ? null : payments.DashboardUrl(o.DisputeId), o.RefundFailure);
    }

    /// <summary>
    /// Ships a paid order. All or nothing: each line's reservation becomes an Issue movement (OnHand and Reserved
    /// both drop), then the order is marked shipped. If any line's reservation is gone, nothing is kept.
    /// </summary>
    public async Task<AdminOrderDto> ShipAsync(string adminId, string number, ShipOrderRequest? req, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var order = await db.Orders.Include(o => o.Lines)
                .SingleOrDefaultAsync(o => o.Number == number, ct) ?? throw NotFound(number);
            if (order.Status != OrderStatus.Paid)
                throw Conflict($"Order {order.Number} is {order.Status.ToString().ToLowerInvariant()} and can't be shipped.");
            if (Disputes.IsOpen(order.DisputeStatus))
                throw Conflict($"Order {order.Number}'s payment is in dispute, so it can't be shipped until the dispute is resolved in Stripe.");

            var now = clock.GetUtcNow().UtcDateTime;
            var noVariant = new List<string>();
            foreach (var line in order.Lines.OrderBy(l => l.LineNumber)) // always the same order, so two writers can't deadlock
            {
                if (line.VariantId is not int variantId)
                {
                    noVariant.Add(line.Sku);
                    continue;
                }
                var quantity = line.Quantity;
                var level = db.InventoryLevels.Where(l => l.WarehouseId == order.WarehouseId && l.VariantId == variantId);

                // one UPDATE moves both numbers, and only if this order's units are still reserved there
                var issued = await level.Where(l => l.Reserved >= quantity && l.OnHand >= quantity)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(l => l.OnHand, l => l.OnHand - quantity)
                        .SetProperty(l => l.Reserved, l => l.Reserved - quantity), ct);
                if (issued == 0)
                    throw Conflict($"{line.Sku} no longer has {quantity} reserved for this order. Check the inventory before shipping.");

                // the UPDATE holds a lock on that row until we commit, so this read sees our value and no one else's
                var onHandAfter = await level.Select(l => l.OnHand).SingleAsync(ct);
                db.StockMovements.Add(new StockMovement
                {
                    WarehouseId = order.WarehouseId,
                    VariantId = variantId,
                    Type = MovementType.Issue,
                    Quantity = -quantity,
                    OnHandAfter = onHandAfter,
                    Reason = $"Shipped order {order.Number}",
                    Reference = order.Number,
                    CreatedAt = now,
                    CreatedById = adminId,
                });
            }

            order.Status = OrderStatus.Shipped;
            order.ShippedAt = now;
            order.Carrier = Blank(req?.Carrier);
            order.TrackingNumber = Blank(req?.TrackingNumber);
            var note = noVariant.Count == 0 ? "Shipped." : $"Shipped. No stock movement for {string.Join(", ", noVariant)} (variant deleted).";
            order.Events.Add(new OrderEvent { Status = OrderStatus.Shipped, At = now, ById = adminId, Note = Clip(note) });
            await SaveOrderAsync(order, ct);
            await tx.CommitAsync(ct);
        });
        return await AdminGetAsync(number, ct);
    }

    /// <summary>The store cancels for the customer (damaged at packing, fraud…): same as their cancel, plus a reason.</summary>
    public async Task<AdminOrderDto> AdminCancelAsync(string adminId, string number, string reason, CancellationToken ct)
    {
        await CancelCoreAsync(number, ownerId: null, byId: adminId, $"Cancelled by the store: {reason.Trim().TrimEnd('.')}. Payment refunded.", ct);
        return await AdminGetAsync(number, ct);
    }

    // ---------------- shared ----------------

    /// <summary>Loads one order with everything its views show. ownerId null = any customer's (admin).</summary>
    private async Task<Order> LoadAsync(string number, string? ownerId, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Include(x => x.Lines.OrderBy(l => l.LineNumber)).ThenInclude(l => l.Variant!).ThenInclude(v => v.Product)
            .Include(x => x.Events.OrderBy(ev => ev.At).ThenBy(ev => ev.Id))
            .Include(x => x.User)
            .Include(x => x.Warehouse)
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Number == number && (ownerId == null || x.UserId == ownerId), ct) ?? throw NotFound(number);

    private static OrderDto ToDto(Order o)
    {
        var a = o.Address;
        return new OrderDto(
            o.Number, o.Status, o.PlacedAt, o.Currency, o.Subtotal, o.ShippingCost, o.Total, o.Lines.Sum(l => l.Quantity),
            o.Lines.Select(l => new OrderLineDto(l.Sku, l.ProductName, l.VariantName, l.Variant?.Product.Slug, l.UnitPrice, l.Quantity, l.LineTotal)).ToList(),
            new AddressDto(a.FullName, a.Line1, a.Line2, a.City, a.State, a.PostalCode, a.Country, a.Phone),
            o.Events.Select(ev => new OrderEventDto(ev.Status, ev.At, ev.Note)).ToList(),
            o.ShippedAt, o.Carrier, o.TrackingNumber,
            CanCancel: o.Status == OrderStatus.Paid && !Disputes.IsOpen(o.DisputeStatus));
    }

    /// <summary>
    /// Cancels a paid order: releases its reservation, records the event, refunds. Shared by the customer's cancel
    /// (ownerId = them, byId = null) and the store's (ownerId = null, byId = the admin), so the rules live in one place.
    /// </summary>
    private async Task CancelCoreAsync(string number, string? ownerId, string? byId, string note, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var order = await db.Orders.Include(o => o.Lines)
                .SingleOrDefaultAsync(o => o.Number == number && (ownerId == null || o.UserId == ownerId), ct) ?? throw NotFound(number);
            if (order.Status != OrderStatus.Paid)
                throw Conflict($"Order {order.Number} is {order.Status.ToString().ToLowerInvariant()} and can't be cancelled.");
            // Stripe refuses to refund a disputed charge: the money is already held by the bank
            if (Disputes.IsOpen(order.DisputeStatus))
                throw Conflict($"Order {order.Number}'s payment is in dispute, so it can't be cancelled and refunded here. Resolve the dispute in Stripe.");

            await ReleaseReservationAsync(order, ct);

            order.Status = OrderStatus.Cancelled;
            order.Events.Add(new OrderEvent { Status = OrderStatus.Cancelled, At = clock.GetUtcNow().UtcDateTime, ById = byId, Note = Clip(note) });
            await SaveOrderAsync(order, ct);

            if (order.PaymentId is not null)
            {
                order.RefundId = await payments.RefundAsync(order.PaymentId, ct); // refunding twice returns the same refund
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        });
    }

    /// <summary>
    /// Gives a paid order's reserved units back to its almacén. Runs inside the caller's transaction; the order's
    /// Lines must be loaded. Shared by cancelling here and by a refund made in Stripe (StripeWebhookService).
    /// </summary>
    internal async Task ReleaseReservationAsync(Order order, CancellationToken ct)
    {
        foreach (var line in order.Lines.Where(l => l.VariantId is not null).OrderBy(l => l.LineNumber))
        {
            var (variantId, quantity) = (line.VariantId, line.Quantity);
            await db.InventoryLevels
                .Where(l => l.WarehouseId == order.WarehouseId && l.VariantId == variantId && l.Reserved >= quantity)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.Reserved, l => l.Reserved - quantity), ct);
        }
    }

    /// <summary>RowVersion: if someone else changed the order since we read it (a cancel racing a ship), the UPDATE matches nothing and EF throws.</summary>
    private async Task SaveOrderAsync(Order order, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Conflict($"Order {order.Number} changed at the same moment. Reload it.");
        }
    }

    // ---------------- helpers ----------------

    private Task<string?> NumberForKeyAsync(string userId, string key, CancellationToken ct) =>
        db.Orders.Where(o => o.UserId == userId && o.IdempotencyKey == key).Select(o => o.Number).SingleOrDefaultAsync(ct);

    private static ShippingAddress ToEntity(AddressDto a) => new()
    {
        FullName = a.FullName.Trim(),
        Line1 = a.Line1.Trim(),
        Line2 = string.IsNullOrWhiteSpace(a.Line2) ? null : a.Line2.Trim(),
        City = a.City.Trim(),
        State = a.State.Trim(),
        PostalCode = a.PostalCode.Trim(),
        Country = a.Country.Trim(),
        Phone = a.Phone.Trim(),
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>OrderEvents.Note holds 200 characters; a long list of SKUs is cut with an ellipsis.</summary>
    internal static string Clip(string note) => note.Length <= 200 ? note : note[..199] + "…";

    private static string Money(decimal amount) => amount.ToString("C", CultureInfo.GetCultureInfo("en-US"));

    private static bool IsUniqueViolation(DbUpdateException e) => e.InnerException is SqlException { Number: 2601 or 2627 };

    private static OrderException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    private static OrderException NotFound(string number) => new(StatusCodes.Status404NotFound, $"No order {number}.");
}
