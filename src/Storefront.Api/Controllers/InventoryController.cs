using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Catalog;
using Storefront.Api.Common;
using Storefront.Api.Data;
using Storefront.Api.Inventory;

namespace Storefront.Api.Controllers;

/// <summary>Existencias, movements and transfers. Admin only; every movement records the signed-in admin.</summary>
[ApiController]
[Route("api/inventory")]
[Authorize(Roles = AppRoles.Admin)]
public class InventoryController(InventoryService inventory) : ControllerBase
{
    [HttpGet]
    public Task<PagedResult<InventoryRowDto>> List([FromQuery] InventoryQuery q, CancellationToken ct) =>
        inventory.ListInventoryAsync(q, ct);

    [HttpPut("reorder-point")]
    public async Task<IActionResult> SetReorderPoint(ReorderPointRequest req, CancellationToken ct)
    {
        await inventory.SetReorderPointAsync(req, ct);
        return NoContent();
    }

    [HttpGet("movements")]
    public Task<PagedResult<MovementDto>> Movements([FromQuery] MovementQuery q, CancellationToken ct) =>
        inventory.ListMovementsAsync(q, ct);

    [HttpPost("movements")]
    public async Task<ActionResult<MovementDto>> Record(MovementRequest req, CancellationToken ct)
    {
        var movement = await inventory.RecordMovementAsync(req, User.Id(), ct);
        return Created($"/api/inventory/movements/{movement.Id}", movement);
    }

    [HttpPost("transfers")]
    public async Task<ActionResult<TransferDto>> Transfer(TransferRequest req, CancellationToken ct)
    {
        var transfer = await inventory.TransferAsync(req, User.Id(), ct);
        return Created($"/api/inventory/movements?transfer={transfer.TransferId}", transfer);
    }
}
