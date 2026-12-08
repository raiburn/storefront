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
/// Turns a customer's cart into a paid order (reserving its stock in the fulfillment almacén), lists their
/// orders and cancels one that hasn't shipped.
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

                // 3. charge. Declined: throwing rolls back the reservation and the order.
                var card = new PaymentCard(req.Payment.Number, req.Payment.ExpMonth, req.Payment.ExpYear, req.Payment.Cvc);
                var charge = await payments.ChargeAsync(
                    new ChargeRequest(order.Total, order.Currency, card, $"{userId}:{key}:{attempt}", $"Storefront order {order.Number}"), ct);
                if (!charge.Approved) throw new OrderException(StatusCodes.Status402PaymentRequired, charge.DeclineReason ?? "Your card was declined.");
                chargedId = charge.PaymentId;
                order.PaymentId = charge.PaymentId;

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
    public async Task<OrderDto> GetAsync(string userId, string number, CancellationToken ct)
    {
        var o = await db.Orders.AsNoTracking()
            .Include(x => x.Lines.OrderBy(l => l.LineNumber)).ThenInclude(l => l.Variant!).ThenInclude(v => v.Product)
            .Include(x => x.Events.OrderBy(ev => ev.At).ThenBy(ev => ev.Id))
            .AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Number == number && x.UserId == userId, ct) ?? throw NotFound(number);

        var a = o.Address;
        return new OrderDto(
            o.Number, o.Status, o.PlacedAt, o.Currency, o.Subtotal, o.ShippingCost, o.Total, o.Lines.Sum(l => l.Quantity),
            o.Lines.Select(l => new OrderLineDto(l.Sku, l.ProductName, l.VariantName, l.Variant?.Product.Slug, l.UnitPrice, l.Quantity, l.LineTotal)).ToList(),
            new AddressDto(a.FullName, a.Line1, a.Line2, a.City, a.State, a.PostalCode, a.Country, a.Phone),
            o.Events.Select(ev => new OrderEventDto(ev.Status, ev.At, ev.Note)).ToList(),
            CanCancel: o.Status == OrderStatus.Paid);
    }

    /// <summary>Only a paid, unshipped order: releases its reservation, refunds the charge, records the event.</summary>
    public async Task<OrderDto> CancelAsync(string userId, string number, CancellationToken ct)
    {
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var order = await db.Orders.Include(o => o.Lines)
                .SingleOrDefaultAsync(o => o.Number == number && o.UserId == userId, ct) ?? throw NotFound(number);
            if (order.Status != OrderStatus.Paid)
                throw Conflict($"Order {order.Number} is {order.Status.ToString().ToLowerInvariant()} and can't be cancelled.");

            foreach (var line in order.Lines.Where(l => l.VariantId is not null))
            {
                var (variantId, quantity) = (line.VariantId, line.Quantity);
                await db.InventoryLevels
                    .Where(l => l.WarehouseId == order.WarehouseId && l.VariantId == variantId && l.Reserved >= quantity)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.Reserved, l => l.Reserved - quantity), ct);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            order.Status = OrderStatus.Cancelled;
            order.Events.Add(new OrderEvent { Status = OrderStatus.Cancelled, At = now, Note = "Cancelled by the customer. Payment refunded." });
            try
            {
                // RowVersion: if another request cancelled it first, this UPDATE matches nothing and EF throws
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw Conflict($"Order {order.Number} changed at the same moment. Reload it.");
            }

            if (order.PaymentId is not null)
            {
                order.RefundId = await payments.RefundAsync(order.PaymentId, ct); // refunding twice returns the same refund
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        });
        return await GetAsync(userId, number, ct);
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

    private static string Money(decimal amount) => amount.ToString("C", CultureInfo.GetCultureInfo("en-US"));

    private static bool IsUniqueViolation(DbUpdateException e) => e.InnerException is SqlException { Number: 2601 or 2627 };

    private static OrderException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    private static OrderException NotFound(string number) => new(StatusCodes.Status404NotFound, $"No order {number}.");
}
