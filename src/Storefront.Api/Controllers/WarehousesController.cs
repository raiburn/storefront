using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Storefront.Api.Data;
using Storefront.Api.Inventory;

namespace Storefront.Api.Controllers;

/// <summary>Almacenes. Admin only.</summary>
[ApiController]
[Route("api/warehouses")]
[Authorize(Roles = AppRoles.Admin)]
public class WarehousesController(InventoryService inventory) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<WarehouseDto>> List(CancellationToken ct) => inventory.ListWarehousesAsync(ct);

    [HttpPost]
    public async Task<ActionResult<WarehouseDto>> Create(CreateWarehouseRequest req, CancellationToken ct)
    {
        var created = await inventory.CreateWarehouseAsync(req, ct);
        return Created($"/api/warehouses/{created.Code}", created);
    }

    [HttpPatch("{code}")]
    public Task<WarehouseDto> Update(string code, UpdateWarehouseRequest req, CancellationToken ct) =>
        inventory.UpdateWarehouseAsync(code, req, ct);
}
