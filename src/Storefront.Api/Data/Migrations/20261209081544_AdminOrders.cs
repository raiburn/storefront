using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Storefront.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AdminOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Carrier",
                table: "Orders",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ShippedAt",
                table: "Orders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackingNumber",
                table: "Orders",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ById",
                table: "OrderEvents",
                type: "nvarchar(450)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_Reference",
                table: "StockMovements",
                column: "Reference");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_PlacedAt",
                table: "Orders",
                columns: new[] { "Status", "PlacedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_ShippedAt",
                table: "Orders",
                sql: "([Status] = 'Shipped' AND [ShippedAt] IS NOT NULL) OR ([Status] <> 'Shipped' AND [ShippedAt] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_OrderEvents_ById",
                table: "OrderEvents",
                column: "ById");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderEvents_AspNetUsers_ById",
                table: "OrderEvents",
                column: "ById",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderEvents_AspNetUsers_ById",
                table: "OrderEvents");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_Reference",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_Orders_Status_PlacedAt",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_ShippedAt",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_OrderEvents_ById",
                table: "OrderEvents");

            migrationBuilder.DropColumn(
                name: "Carrier",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ShippedAt",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "TrackingNumber",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ById",
                table: "OrderEvents");
        }
    }
}
