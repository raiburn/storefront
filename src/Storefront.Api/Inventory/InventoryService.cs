using System.Linq.Expressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;

namespace Storefront.Api.Inventory;

public class InventoryException(int status, string message, IDictionary<string, string[]>? errors = null)
    : AppException(status, message, errors)
{
    public static InventoryException Invalid(string field, string message) =>
        new(StatusCodes.Status400BadRequest, "One or more validation errors occurred.", new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>Almacenes, existencias and the stock ledger. Every change to on hand writes a StockMovement.</summary>
public class InventoryService(StoreDbContext db, TimeProvider clock)
{
    public const int MaxPageSize = 200;
    public const string StaleStock = "Stock changed while you were saving. Reload and try again.";

    // ---------------- almacenes ----------------

    public async Task<IReadOnlyList<WarehouseDto>> ListWarehousesAsync(CancellationToken ct) =>
        await db.Warehouses
            .OrderByDescending(w => w.IsFulfillment).ThenBy(w => w.Code)
            .Select(ToWarehouseDto)
            .ToListAsync(ct);

    public async Task<WarehouseDto> CreateWarehouseAsync(CreateWarehouseRequest req, CancellationToken ct)
    {
        var code = NormalizeCode(req.Code);
        var name = req.Name.Trim();
        if (name.Length == 0) throw InventoryException.Invalid("name", "The name is required.");
        if (await db.Warehouses.AnyAsync(w => w.Code == code, ct)) throw CodeTaken(code);

        db.Warehouses.Add(new Warehouse { Code = code, Name = name });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            throw CodeTaken(code); // someone created the same code between our check and our insert
        }
        return await db.Warehouses.Where(w => w.Code == code).Select(ToWarehouseDto).SingleAsync(ct);
    }

    public async Task<WarehouseDto> UpdateWarehouseAsync(string code, UpdateWarehouseRequest req, CancellationToken ct)
    {
        code = NormalizeCode(code);
        var w = await db.Warehouses.SingleOrDefaultAsync(x => x.Code == code, ct) ?? throw WarehouseNotFound(code);

        if (req.Name is not null)
        {
            var name = req.Name.Trim();
            if (name.Length == 0) throw InventoryException.Invalid("name", "The name can't be empty.");
            w.Name = name;
        }

        // exactly one almacén ships: the flag can move to another almacén, never just switch off
        if (req.IsFulfillment == false && w.IsFulfillment)
            throw Conflict("Exactly one almacén ships online orders. Make another almacén the shipping one instead.");
        var becomesShipping = req.IsFulfillment == true && !w.IsFulfillment;
        var willBeActive = req.IsActive ?? w.IsActive;
        if ((w.IsFulfillment || becomesShipping) && !willBeActive)
            throw Conflict("The almacén that ships online orders must stay active.");
        w.IsActive = willBeActive;

        if (!becomesShipping)
        {
            await db.SaveChangesAsync(ct);
        }
        else
        {
            // two steps that must both happen: clear the old shipper, then set the new one. Separate statements,
            // because the filtered unique index rejects two shippers even for an instant. One transaction,
            // run by the execution strategy so a transient failure retries the whole unit.
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.Warehouses.Where(x => x.IsFulfillment).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsFulfillment, false), ct);
                w.IsFulfillment = true;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
        }
        return await db.Warehouses.Where(x => x.Id == w.Id).Select(ToWarehouseDto).SingleAsync(ct);
    }

    // ---------------- existencias ----------------

    public async Task<PagedResult<InventoryRowDto>> ListInventoryAsync(InventoryQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);

        var levels = db.InventoryLevels.AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Warehouse))
        {
            var code = NormalizeCode(q.Warehouse);
            levels = levels.Where(i => i.Warehouse.Code == code);
        }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim();
            levels = levels.Where(i => i.Variant.Sku.Contains(term) || i.Variant.Product.Name.Contains(term));
        }
        if (q.LowStock)
            levels = levels.Where(i => i.ReorderPoint != null && i.OnHand - i.Reserved <= i.ReorderPoint);

        var total = await levels.CountAsync(ct);
        var items = await levels
            .OrderBy(i => i.Warehouse.Code).ThenBy(i => i.Variant.Sku)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new InventoryRowDto(
                i.Warehouse.Code,
                i.Variant.Sku,
                i.Variant.Product.Name,
                i.Variant.Name,
                i.OnHand,
                i.Reserved,
                i.OnHand - i.Reserved, // not i.Available: EF can't see inside a C# getter
                i.ReorderPoint,
                i.ReorderPoint != null && i.OnHand - i.Reserved <= i.ReorderPoint))
            .ToListAsync(ct);
        return new PagedResult<InventoryRowDto>(items, page, pageSize, total);
    }

    public async Task SetReorderPointAsync(ReorderPointRequest req, CancellationToken ct)
    {
        var (warehouse, variantId) = await ResolveAsync(req.Warehouse, req.Sku, ct);
        var level = await LevelAsync(warehouse.Id, variantId, ct);
        level.ReorderPoint = req.ReorderPoint;
        await SaveStockAsync(ct);
    }

    // ---------------- movimientos ----------------

    public async Task<MovementDto> RecordMovementAsync(MovementRequest req, string userId, CancellationToken ct)
    {
        var (warehouse, variantId) = await ResolveAsync(req.Warehouse, req.Sku, ct);
        EnsureActive(warehouse);
        var level = await LevelAsync(warehouse.Id, variantId, ct);

        // a switch expression: each arm returns the signed change; `?? throw` rejects a missing number inline
        var change = req.Type switch
        {
            MovementType.Receipt => req.Quantity ?? throw InventoryException.Invalid("quantity", "A receipt needs a quantity."),
            MovementType.Issue => -(req.Quantity ?? throw InventoryException.Invalid("quantity", "An issue needs a quantity.")),
            MovementType.Adjustment => (req.CountedQuantity ?? throw InventoryException.Invalid("countedQuantity", "An adjustment needs the counted quantity.")) - level.OnHand,
            _ => throw InventoryException.Invalid("type", "Use receipt, issue or adjustment. Transfers go to /api/inventory/transfers."),
        };

        if (req.Type == MovementType.Issue && -change > level.Available)
            throw Conflict($"Only {level.Available} of {req.Sku} available in {warehouse.Code}.");
        if (req.Type == MovementType.Adjustment && level.OnHand + change < level.Reserved)
            throw Conflict($"Counted {level.OnHand + change}, but {level.Reserved} are reserved for orders. Release them first.");

        level.OnHand += change;
        var movement = NewMovement(level, req.Type!.Value, change, req.Reason, req.Reference, userId, transferId: null);
        db.StockMovements.Add(movement);
        await SaveStockAsync(ct); // one SaveChanges = one transaction: the level and its movement save together or not at all

        return await db.StockMovements.Where(m => m.Id == movement.Id).Select(ToMovementDto).SingleAsync(ct);
    }

    public async Task<TransferDto> TransferAsync(TransferRequest req, string userId, CancellationToken ct)
    {
        if (string.Equals(req.From.Trim(), req.To.Trim(), StringComparison.OrdinalIgnoreCase))
            throw InventoryException.Invalid("to", "Pick a different almacén to transfer to.");

        var (from, variantId) = await ResolveAsync(req.From, req.Sku, ct);
        var (to, _) = await ResolveAsync(req.To, req.Sku, ct);
        EnsureActive(from);
        EnsureActive(to);

        var source = await LevelAsync(from.Id, variantId, ct);
        if (source.Available < req.Quantity)
            throw Conflict($"Only {source.Available} of {req.Sku} available in {from.Code}.");
        var destination = await LevelAsync(to.Id, variantId, ct);

        source.OnHand -= req.Quantity;
        destination.OnHand += req.Quantity;
        var transferId = Guid.NewGuid();
        var outgoing = NewMovement(source, MovementType.TransferOut, -req.Quantity, req.Reason, req.Reference, userId, transferId);
        var incoming = NewMovement(destination, MovementType.TransferIn, req.Quantity, req.Reason, req.Reference, userId, transferId);
        db.StockMovements.AddRange(outgoing, incoming);
        // both levels and both movements go in one SaveChanges, so EF wraps them in one transaction:
        // if either level was changed by someone else meanwhile, nothing at all is saved
        await SaveStockAsync(ct);

        var sides = await db.StockMovements.Where(m => m.TransferId == transferId).Select(ToMovementDto).ToListAsync(ct);
        return new TransferDto(transferId, sides.Single(m => m.Quantity < 0), sides.Single(m => m.Quantity > 0));
    }

    public async Task<PagedResult<MovementDto>> ListMovementsAsync(MovementQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);

        var movements = db.StockMovements.AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Warehouse))
        {
            var code = NormalizeCode(q.Warehouse);
            movements = movements.Where(m => m.Warehouse.Code == code);
        }
        if (!string.IsNullOrWhiteSpace(q.Sku))
        {
            var sku = q.Sku.Trim();
            movements = movements.Where(m => m.Variant.Sku == sku);
        }
        if (!string.IsNullOrWhiteSpace(q.Reference))
        {
            var reference = q.Reference.Trim();
            movements = movements.Where(m => m.Reference == reference);
        }

        var total = await movements.CountAsync(ct);
        var items = await movements
            .OrderByDescending(m => m.Id) // ids grow with time, and unlike CreatedAt they never tie
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(ToMovementDto)
            .ToListAsync(ct);
        return new PagedResult<MovementDto>(items, page, pageSize, total);
    }

    // ---------------- helpers ----------------

    /// <summary>
    /// An Expression, not a plain lambda: EF reads it as a tree and turns it into SQL columns.
    /// Written once, reused by every query that returns warehouses.
    /// </summary>
    private static readonly Expression<Func<Warehouse, WarehouseDto>> ToWarehouseDto = w =>
        new WarehouseDto(w.Code, w.Name, w.IsActive, w.IsFulfillment, w.Levels.Count(l => l.OnHand > 0), w.Levels.Sum(l => l.OnHand));

    private static readonly Expression<Func<StockMovement, MovementDto>> ToMovementDto = m =>
        new MovementDto(
            m.Id, m.Warehouse.Code, m.Variant.Sku, m.Variant.Product.Name, m.Variant.Name,
            m.Type, m.Quantity, m.OnHandAfter, m.Reason, m.Reference, m.CreatedAt,
            m.CreatedBy != null ? m.CreatedBy.DisplayName : null,
            m.TransferId);

    private static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

    /// <summary>Finds the almacén and the variant, or 404s naming the one that's missing. Returns a tuple.</summary>
    private async Task<(Warehouse Warehouse, int VariantId)> ResolveAsync(string code, string sku, CancellationToken ct)
    {
        code = NormalizeCode(code);
        var warehouse = await db.Warehouses.SingleOrDefaultAsync(w => w.Code == code, ct) ?? throw WarehouseNotFound(code);
        var variantId = await db.ProductVariants.Where(v => v.Sku == sku.Trim()).Select(v => (int?)v.Id).SingleOrDefaultAsync(ct)
            ?? throw new InventoryException(StatusCodes.Status404NotFound, $"No variant with SKU {sku}.");
        return (warehouse, variantId);
    }

    /// <summary>The existencia for this variant in this almacén; a new empty one (not saved yet) if it has never had stock.</summary>
    private async Task<InventoryLevel> LevelAsync(int warehouseId, int variantId, CancellationToken ct)
    {
        var level = await db.InventoryLevels.SingleOrDefaultAsync(i => i.WarehouseId == warehouseId && i.VariantId == variantId, ct);
        if (level is null)
        {
            level = new InventoryLevel { WarehouseId = warehouseId, VariantId = variantId };
            db.InventoryLevels.Add(level);
        }
        return level;
    }

    private StockMovement NewMovement(InventoryLevel level, MovementType type, int quantity, string reason, string? reference, string userId, Guid? transferId) => new()
    {
        WarehouseId = level.WarehouseId,
        VariantId = level.VariantId,
        Type = type,
        Quantity = quantity,
        OnHandAfter = level.OnHand,
        Reason = reason.Trim(),
        Reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(),
        CreatedAt = clock.GetUtcNow().UtcDateTime,
        CreatedById = userId,
        TransferId = transferId,
    };

    /// <summary>Saves stock changes; a lost race (stale RowVersion, or two first receipts at once) becomes a 409.</summary>
    private async Task SaveStockAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Conflict(StaleStock);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            throw Conflict(StaleStock);
        }
    }

    private static void EnsureActive(Warehouse w)
    {
        if (!w.IsActive) throw Conflict($"Almacén {w.Code} is inactive. Activate it to move stock.");
    }

    // 2601 / 2627: SQL Server's "duplicate key" errors (unique index / unique constraint)
    private static bool IsUniqueViolation(DbUpdateException e) => e.InnerException is SqlException { Number: 2601 or 2627 };

    private static InventoryException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    private static InventoryException CodeTaken(string code) => Conflict($"Almacén code {code} is already used.");
    private static InventoryException WarehouseNotFound(string code) => new(StatusCodes.Status404NotFound, $"No almacén with code {code}.");
}
