using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Storefront.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Almacen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Warehouses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsFulfillment = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warehouses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InventoryLevels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WarehouseId = table.Column<int>(type: "int", nullable: false),
                    VariantId = table.Column<int>(type: "int", nullable: false),
                    OnHand = table.Column<int>(type: "int", nullable: false),
                    Reserved = table.Column<int>(type: "int", nullable: false),
                    ReorderPoint = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryLevels", x => x.Id);
                    table.CheckConstraint("CK_InventoryLevels_OnHand", "[OnHand] >= 0");
                    table.CheckConstraint("CK_InventoryLevels_ReorderPoint", "[ReorderPoint] IS NULL OR [ReorderPoint] >= 0");
                    table.CheckConstraint("CK_InventoryLevels_Reserved", "[Reserved] >= 0 AND [Reserved] <= [OnHand]");
                    table.ForeignKey(
                        name: "FK_InventoryLevels_ProductVariants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "ProductVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryLevels_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StockMovements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    WarehouseId = table.Column<int>(type: "int", nullable: false),
                    VariantId = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    OnHandAfter = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    TransferId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockMovements", x => x.Id);
                    table.CheckConstraint("CK_StockMovements_OnHandAfter", "[OnHandAfter] >= 0");
                    table.ForeignKey(
                        name: "FK_StockMovements_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_ProductVariants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "ProductVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StockMovements_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryLevels_VariantId",
                table: "InventoryLevels",
                column: "VariantId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryLevels_WarehouseId_VariantId",
                table: "InventoryLevels",
                columns: new[] { "WarehouseId", "VariantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CreatedById",
                table: "StockMovements",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_TransferId",
                table: "StockMovements",
                column: "TransferId");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_VariantId_CreatedAt",
                table: "StockMovements",
                columns: new[] { "VariantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_WarehouseId_CreatedAt",
                table: "StockMovements",
                columns: new[] { "WarehouseId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_Code",
                table: "Warehouses",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_IsFulfillment",
                table: "Warehouses",
                column: "IsFulfillment",
                unique: true,
                filter: "[IsFulfillment] = 1");

            // ---- written by hand: move today's stock into the new tables BEFORE dropping the column ----
            // every database gets a MAIN almacén, and it ships online orders
            migrationBuilder.Sql("""
                INSERT INTO Warehouses (Code, Name, IsActive, IsFulfillment)
                VALUES ('MAIN', 'Main warehouse', 1, 1);
                """);

            // one existencia per variant in MAIN, holding the old Stock number
            migrationBuilder.Sql("""
                INSERT INTO InventoryLevels (WarehouseId, VariantId, OnHand, Reserved)
                SELECT w.Id, v.Id, v.Stock, 0
                FROM ProductVariants v CROSS JOIN Warehouses w
                WHERE w.Code = 'MAIN';
                """);

            // the ledger starts with an opening balance, so every unit on hand is explained by a movement
            migrationBuilder.Sql("""
                INSERT INTO StockMovements (WarehouseId, VariantId, Type, Quantity, OnHandAfter, Reason, CreatedAt)
                SELECT w.Id, v.Id, 'OpeningBalance', v.Stock, v.Stock, 'Opening balance', SYSUTCDATETIME()
                FROM ProductVariants v CROSS JOIN Warehouses w
                WHERE w.Code = 'MAIN' AND v.Stock > 0;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProductVariants_Stock",
                table: "ProductVariants");

            migrationBuilder.DropColumn(
                name: "Stock",
                table: "ProductVariants");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // going back: put the column back first and fill it with each variant's on hand across all almacenes
            migrationBuilder.AddColumn<int>(
                name: "Stock",
                table: "ProductVariants",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProductVariants_Stock",
                table: "ProductVariants",
                sql: "[Stock] >= 0");

            migrationBuilder.Sql("""
                UPDATE v SET Stock = ISNULL((SELECT SUM(i.OnHand) FROM InventoryLevels i WHERE i.VariantId = v.Id), 0)
                FROM ProductVariants v;
                """);

            migrationBuilder.DropTable(
                name: "InventoryLevels");

            migrationBuilder.DropTable(
                name: "StockMovements");

            migrationBuilder.DropTable(
                name: "Warehouses");
        }
    }
}
