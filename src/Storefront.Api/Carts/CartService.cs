using Microsoft.EntityFrameworkCore;
using Storefront.Api.Common;
using Storefront.Api.Data;

namespace Storefront.Api.Carts;

public class CartException(int status, string message, IDictionary<string, string[]>? errors = null)
    : AppException(status, message, errors);

/// <summary>
/// Guest and customer carts. Adding to a cart does not reserve stock (checkout will); every read re-checks
/// each line against today's price and the fulfillment almacén's available units.
/// </summary>
public class CartService(StoreDbContext db, TimeProvider clock)
{
    public const int MaxQuantity = StoreDbContext.MaxCartQuantity;

    public async Task<CartDto> GetAsync(CartOwner owner, CancellationToken ct) =>
        await FindIdAsync(owner, ct) is { } id ? await ReadAsync(id, ct) : CartDto.Empty;

    public async Task<CartResult> AddAsync(CartOwner owner, string sku, int quantity, CancellationToken ct)
    {
        if (quantity is < 1 or > MaxQuantity) throw InvalidQuantity(1);
        var variant = await SellableAsync(sku, ct) ?? throw NotFound(sku);
        var (cart, created) = await FindOrCreateAsync(owner, ct);

        var line = cart.Items.Find(i => i.VariantId == variant.Id);
        var wanted = (line?.Quantity ?? 0) + quantity;
        if (wanted > MaxQuantity)
            throw Conflict($"A cart line holds at most {MaxQuantity}. You already have {line!.Quantity} of {variant.Sku}.");
        if (wanted > variant.Available)
            throw Conflict(variant.Available == 0 ? $"{variant.Sku} is out of stock." : $"Only {variant.Available} of {variant.Sku} available.");

        if (line is null)
            cart.Items.Add(new CartItem { VariantId = variant.Id, Quantity = wanted, UnitPriceWhenAdded = variant.Price, AddedAt = Now });
        else
        {
            line.Quantity = wanted;
            line.UnitPriceWhenAdded = variant.Price; // adding again means they saw today's price
        }
        cart.UpdatedAt = Now;
        await SaveAsync(ct);
        return new CartResult(await ReadAsync(cart.Id, ct), created && owner.UserId is null ? cart.Id : null);
    }

    public async Task<CartDto> SetQuantityAsync(CartOwner owner, string sku, int quantity, CancellationToken ct)
    {
        if (quantity is < 0 or > MaxQuantity) throw InvalidQuantity(0);
        if (quantity == 0) return await RemoveAsync(owner, sku, ct);

        var id = await FindIdAsync(owner, ct) ?? throw NotInCart(sku);
        var line = await db.CartItems.Include(i => i.Variant).ThenInclude(v => v.Product)
            .SingleOrDefaultAsync(i => i.CartId == id && i.Variant.Sku == sku.Trim(), ct) ?? throw NotInCart(sku);
        if (!line.Variant.IsActive || !line.Variant.Product.IsActive) throw Conflict($"{line.Variant.Sku} isn't sold any more. Remove it from the cart.");

        // lowering is always allowed (it helps fix a line with too little stock); raising needs the units
        if (quantity > line.Quantity)
        {
            var available = await AvailableAsync(line.VariantId, ct);
            if (quantity > available) throw Conflict($"Only {available} of {line.Variant.Sku} available.");
        }
        line.Quantity = quantity;
        await TouchAsync(id, ct);
        await SaveAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>Idempotent: removing a line that isn't there just returns the cart.</summary>
    public async Task<CartDto> RemoveAsync(CartOwner owner, string sku, CancellationToken ct)
    {
        if (await FindIdAsync(owner, ct) is not { } id) return CartDto.Empty;
        var trimmed = sku.Trim();
        // ExecuteDeleteAsync: one DELETE … WHERE in SQL, no loading rows first
        await db.CartItems.Where(i => i.CartId == id && i.Variant.Sku == trimmed).ExecuteDeleteAsync(ct);
        await TouchAsync(id, ct);
        await db.SaveChangesAsync(ct);
        return await ReadAsync(id, ct);
    }

    public async Task<CartDto> ClearAsync(CartOwner owner, CancellationToken ct)
    {
        if (await FindIdAsync(owner, ct) is not { } id) return CartDto.Empty;
        await db.CartItems.Where(i => i.CartId == id).ExecuteDeleteAsync(ct);
        return CartDto.Empty;
    }

    /// <summary>
    /// Sign-in: moves a guest cart's lines into the customer's cart and deletes the guest cart, in one transaction.
    /// The same SKU adds up, capped at the line maximum and at what's available. Returns a note for each line it
    /// had to cap or drop, for the web app to show.
    /// </summary>
    public async Task<IReadOnlyList<string>> MergeGuestCartAsync(Guid guestCartId, string userId, CancellationToken ct)
    {
        var notes = new List<string>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            notes.Clear(); // the strategy may run this again after a transient failure
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var guest = await db.Carts.Include(c => c.Items).ThenInclude(i => i.Variant).ThenInclude(v => v.Product)
                .SingleOrDefaultAsync(c => c.Id == guestCartId && c.UserId == null, ct);
            if (guest is null) return;

            if (guest.Items.Count > 0)
            {
                var (mine, _) = await FindOrCreateAsync(new CartOwner(userId, null), ct);
                foreach (var g in guest.Items)
                {
                    if (!g.Variant.IsActive || !g.Variant.Product.IsActive)
                    {
                        notes.Add($"{g.Variant.Sku} isn't sold any more, so it wasn't kept.");
                        continue;
                    }
                    var line = mine.Items.Find(i => i.VariantId == g.VariantId);
                    var wanted = (line?.Quantity ?? 0) + g.Quantity;
                    var available = await AvailableAsync(g.VariantId, ct);
                    var kept = Math.Min(wanted, Math.Min(MaxQuantity, Math.Max(available, line?.Quantity ?? 0)));
                    if (kept < wanted)
                        notes.Add(kept == 0
                            ? $"{g.Variant.Sku} is out of stock, so it wasn't kept."
                            : $"{g.Variant.Sku}: kept {kept} of the {wanted} from both carts ({(wanted > MaxQuantity && kept == MaxQuantity ? $"{MaxQuantity} is the most per line" : $"only {available} available")}).");
                    if (kept == 0) continue;

                    if (line is null)
                        mine.Items.Add(new CartItem { VariantId = g.VariantId, Quantity = kept, UnitPriceWhenAdded = g.UnitPriceWhenAdded, AddedAt = g.AddedAt });
                    else
                        line.Quantity = kept;
                }
                mine.UpdatedAt = Now;
            }

            db.Carts.Remove(guest);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        return notes;
    }

    // ---------------- reading ----------------

    /// <summary>Builds the cart from today's data: current prices, stock in the fulfillment almacén, product status.</summary>
    private async Task<CartDto> ReadAsync(Guid cartId, CancellationToken ct)
    {
        var rows = await db.CartItems
            .Where(i => i.CartId == cartId)
            .OrderBy(i => i.AddedAt).ThenBy(i => i.VariantId)
            .Select(i => new
            {
                i.Variant.Sku,
                ProductName = i.Variant.Product.Name,
                ProductSlug = i.Variant.Product.Slug,
                VariantName = i.Variant.Name,
                i.Variant.Product.ImageUrl,
                i.Variant.Price,
                i.Quantity,
                i.UnitPriceWhenAdded,
                Active = i.Variant.IsActive && i.Variant.Product.IsActive, // a retired variant or product
                // the same rule as the catalog: only the almacén that ships online orders counts
                Available = i.Variant.Inventory.Where(l => l.Warehouse.IsFulfillment).Sum(l => l.OnHand - l.Reserved),
            })
            .ToListAsync(ct);

        var lines = rows.Select(r =>
        {
            // a switch expression over a tuple: the first arm that matches wins
            CartProblem? problem = (r.Active, r.Available) switch
            {
                (false, _) => CartProblem.Unavailable,
                (_, <= 0) => CartProblem.OutOfStock,
                (_, var a) when a < r.Quantity => CartProblem.NotEnoughStock,
                _ => null,
            };
            return new CartLineDto(
                r.Sku, r.ProductName, r.ProductSlug, r.VariantName, r.ImageUrl,
                r.Price, r.Quantity, r.Price * r.Quantity, Math.Max(r.Available, 0), problem,
                r.UnitPriceWhenAdded != r.Price ? r.UnitPriceWhenAdded : null);
        }).ToList();

        // money is decimal end to end: no floating-point cents. Lines with problems don't count.
        var subtotal = lines.Where(l => l.Problem is null).Sum(l => l.LineTotal);
        return new CartDto(lines, lines.Sum(l => l.Quantity), subtotal, lines.Any(l => l.Problem is not null));
    }

    // ---------------- helpers ----------------

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private record Sellable(int Id, string Sku, decimal Price, int Available);

    /// <summary>An active variant of an active product, with its price and available units, or null.</summary>
    private Task<Sellable?> SellableAsync(string sku, CancellationToken ct)
    {
        var trimmed = sku.Trim();
        return db.ProductVariants
            .Where(v => v.Sku == trimmed && v.IsActive && v.Product.IsActive)
            .Select(v => new Sellable(v.Id, v.Sku, v.Price, v.Inventory.Where(l => l.Warehouse.IsFulfillment).Sum(l => l.OnHand - l.Reserved)))
            .SingleOrDefaultAsync(ct);
    }

    private Task<int> AvailableAsync(int variantId, CancellationToken ct) =>
        db.InventoryLevels.Where(l => l.VariantId == variantId && l.Warehouse.IsFulfillment).SumAsync(l => l.OnHand - l.Reserved, ct);

    /// <summary>
    /// A guest cookie only opens a cart that has no owner. That's what keeps a guest from reaching a
    /// customer's cart by copying its id.
    /// </summary>
    private Task<Guid?> FindIdAsync(CartOwner owner, CancellationToken ct) => owner switch
    {
        { UserId: { } userId } => db.Carts.Where(c => c.UserId == userId).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct),
        { GuestCartId: { } guestId } => db.Carts.Where(c => c.Id == guestId && c.UserId == null).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct),
        _ => Task.FromResult<Guid?>(null),
    };

    private async Task<(Cart Cart, bool Created)> FindOrCreateAsync(CartOwner owner, CancellationToken ct)
    {
        var id = await FindIdAsync(owner, ct);
        if (id is not null)
            return (await db.Carts.Include(c => c.Items).SingleAsync(c => c.Id == id, ct), false);

        // a guest whose cookie points nowhere (expired, deleted, made up) simply gets a new cart
        var cart = new Cart { UserId = owner.UserId, CreatedAt = Now, UpdatedAt = Now };
        db.Carts.Add(cart);
        return (cart, true);
    }

    private async Task TouchAsync(Guid cartId, CancellationToken ct)
    {
        var cart = await db.Carts.FindAsync([cartId], ct);
        if (cart is not null) cart.UpdatedAt = Now;
    }

    /// <summary>Two first adds at once for the same customer both try to create their cart: the loser gets a 409 and retries.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            throw Conflict("Your cart changed at the same moment. Try again.");
        }
    }

    private static CartException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    private static CartException NotFound(string sku) => new(StatusCodes.Status404NotFound, $"No product for sale with SKU {sku}.");
    private static CartException NotInCart(string sku) => new(StatusCodes.Status404NotFound, $"{sku} isn't in your cart.");
    private static CartException InvalidQuantity(int min) =>
        new(StatusCodes.Status400BadRequest, "One or more validation errors occurred.",
            new Dictionary<string, string[]> { ["quantity"] = [$"Use a quantity from {min} to {MaxQuantity}."] });
}
