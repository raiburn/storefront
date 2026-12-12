using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Storefront.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StripeWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DisputeId",
                table: "Orders",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisputeStatus",
                table: "Orders",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DisputeUpdatedAt",
                table: "Orders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RefundFailure",
                table: "Orders",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StripeEvents",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Type = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StripeEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UnmatchedPayments",
                columns: table => new
                {
                    PaymentIntentId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(10,2)", precision: 10, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nchar(3)", fixedLength: true, maxLength: 3, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RefundId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnmatchedPayments", x => x.PaymentIntentId);
                    table.CheckConstraint("CK_UnmatchedPayments_Refund", "[RefundId] IS NULL OR [ResolvedAt] IS NOT NULL");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_PaymentId",
                table: "Orders",
                column: "PaymentId",
                unique: true,
                filter: "[PaymentId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Dispute",
                table: "Orders",
                sql: "([DisputeId] IS NULL AND [DisputeStatus] IS NULL AND [DisputeUpdatedAt] IS NULL) OR ([DisputeId] IS NOT NULL AND [DisputeStatus] IS NOT NULL AND [DisputeUpdatedAt] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_UnmatchedPayments_CreatedAt",
                table: "UnmatchedPayments",
                column: "CreatedAt",
                filter: "[ResolvedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StripeEvents");

            migrationBuilder.DropTable(
                name: "UnmatchedPayments");

            migrationBuilder.DropIndex(
                name: "IX_Orders_PaymentId",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Dispute",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DisputeId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DisputeStatus",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "DisputeUpdatedAt",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "RefundFailure",
                table: "Orders");
        }
    }
}
