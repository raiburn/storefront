namespace Storefront.Api.Data;

/// <summary>An almacén: a place that holds stock. The code ("MAIN", "HMO-01") is unique and never reused.</summary>
public class Warehouse
{
    public int Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>Inactive almacenes keep their history but take no movements and don't count for the storefront.</summary>
    public bool IsActive { get; set; } = true;
    /// <summary>The almacén that ships online orders. A filtered unique index allows only one.</summary>
    public bool IsFulfillment { get; set; }
    public List<InventoryLevel> Levels { get; set; } = [];
}

/// <summary>
/// An existencia: how many units of one variant one almacén holds. Available = OnHand − Reserved.
/// Many requests update these rows, so RowVersion makes a stale update fail instead of overwriting.
/// </summary>
public class InventoryLevel
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public int VariantId { get; set; }
    public ProductVariant Variant { get; set; } = null!;
    public int OnHand { get; set; }
    /// <summary>Held for orders not shipped yet (filled by checkout later).</summary>
    public int Reserved { get; set; }
    /// <summary>At or below this, the row shows as low stock. Null = no alert.</summary>
    public int? ReorderPoint { get; set; }
    /// <summary>SQL Server bumps this on every update; EF adds it to the WHERE of each UPDATE.</summary>
    public byte[] RowVersion { get; set; } = [];

    public int Available => OnHand - Reserved;
}

public enum MovementType
{
    /// <summary>Stock that existed before the ledger did (written by the migration or the seed).</summary>
    OpeningBalance,
    /// <summary>Entrada: units came in.</summary>
    Receipt,
    /// <summary>Salida: units went out.</summary>
    Issue,
    /// <summary>Ajuste: a physical count replaced the number; Quantity is the difference.</summary>
    Adjustment,
    /// <summary>Traspaso, source side (negative).</summary>
    TransferOut,
    /// <summary>Traspaso, destination side (positive).</summary>
    TransferIn,
}

/// <summary>One line of the ledger. Rows are only ever inserted: a mistake is fixed with an Adjustment.</summary>
public class StockMovement
{
    public long Id { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;
    public int VariantId { get; set; }
    public ProductVariant Variant { get; set; } = null!;
    public MovementType Type { get; set; }
    /// <summary>Signed: +5 came in, −2 went out.</summary>
    public int Quantity { get; set; }
    /// <summary>On hand right after this movement, so the ledger reads like a bank statement.</summary>
    public int OnHandAfter { get; set; }
    public required string Reason { get; set; }
    /// <summary>Outside document, e.g. a purchase order or invoice number.</summary>
    public string? Reference { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>The admin who recorded it. Null only for opening balances.</summary>
    public string? CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
    /// <summary>Same value on both sides of a traspaso.</summary>
    public Guid? TransferId { get; set; }
}
