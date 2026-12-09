using System.ComponentModel.DataAnnotations;
using Storefront.Api.Data;

namespace Storefront.Api.Inventory;

// ---- almacenes ----

public record WarehouseDto(string Code, string Name, bool IsActive, bool IsFulfillment, int Skus, int OnHand);

public record CreateWarehouseRequest(
    [Required, RegularExpression(@"^\s*[A-Za-z0-9-]{2,20}\s*$", ErrorMessage = "Use 2–20 letters, digits or dashes.")] string Code,
    [Required, MaxLength(100)] string Name);

/// <summary>PATCH: only the fields sent change. A null means "leave it as it is".</summary>
public record UpdateWarehouseRequest([MaxLength(100)] string? Name, bool? IsActive, bool? IsFulfillment);

// ---- existencias ----

public record InventoryRowDto(
    string Warehouse,
    string Sku,
    string Product,
    string Variant,
    int OnHand,
    int Reserved,
    int Available,
    int? ReorderPoint,
    bool IsLow);

public class InventoryQuery
{
    public string? Warehouse { get; set; }
    /// <summary>Matches SKU or product name.</summary>
    public string? Search { get; set; }
    /// <summary>Only rows at or below their reorder point.</summary>
    public bool LowStock { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public record ReorderPointRequest(
    [Required] string Warehouse,
    [Required] string Sku,
    [Range(0, 1_000_000)] int? ReorderPoint);

// ---- movimientos ----

/// <summary>
/// Entrada (receipt) and salida (issue) take <c>Quantity</c>; ajuste (adjustment) takes <c>CountedQuantity</c>,
/// the number physically counted, and the API works out the difference.
/// </summary>
public record MovementRequest(
    [Required] string Warehouse,
    [Required] string Sku,
    [Required] MovementType? Type,
    [Range(1, 1_000_000)] int? Quantity,
    [Range(0, 1_000_000)] int? CountedQuantity,
    [Required, MaxLength(200)] string Reason,
    [MaxLength(100)] string? Reference);

public record TransferRequest(
    [Required] string From,
    [Required] string To,
    [Required] string Sku,
    [Range(1, 1_000_000)] int Quantity,
    [Required, MaxLength(200)] string Reason,
    [MaxLength(100)] string? Reference);

public record MovementDto(
    long Id,
    string Warehouse,
    string Sku,
    string Product,
    string Variant,
    MovementType Type,
    int Quantity,
    int OnHandAfter,
    string Reason,
    string? Reference,
    DateTime CreatedAt,
    string? CreatedBy,
    Guid? TransferId);

public record TransferDto(Guid TransferId, MovementDto Out, MovementDto In);

public class MovementQuery
{
    public string? Warehouse { get; set; }
    public string? Sku { get; set; }
    /// <summary>Exact match, e.g. an order number: "SF-100001".</summary>
    public string? Reference { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}
