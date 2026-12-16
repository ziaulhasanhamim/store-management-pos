using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace POSApp.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupplierBalanceEntries_SupplierBalanceId",
                table: "SupplierBalanceEntries");

            migrationBuilder.DropIndex(
                name: "IX_InventoryMovements_ProductId",
                table: "InventoryMovements");

            migrationBuilder.DropIndex(
                name: "IX_CustomerBalanceEntries_CustomerBalanceId",
                table: "CustomerBalanceEntries");

            migrationBuilder.DropIndex(
                name: "IX_CashMovements_CashDrawerId_OccurredAt",
                table: "CashMovements");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_PaidAt",
                table: "SupplierPayments",
                column: "PaidAt");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierBalanceEntries_SupplierBalanceId_OccurredAt",
                table: "SupplierBalanceEntries",
                columns: new[] { "SupplierBalanceId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Sales_Status_SoldAt",
                table: "Sales",
                columns: new[] { "Status", "SoldAt" },
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Purchases_SupplierId_Status_ReceivedAt",
                table: "Purchases",
                columns: new[] { "SupplierId", "Status", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_PaidAt",
                table: "Payments",
                column: "PaidAt");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovements_OccurredAt",
                table: "InventoryMovements",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovements_ProductId_OccurredAt",
                table: "InventoryMovements",
                columns: new[] { "ProductId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovements_StockLocationId_OccurredAt",
                table: "InventoryMovements",
                columns: new[] { "StockLocationId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerBalanceEntries_CustomerBalanceId_OccurredAt",
                table: "CustomerBalanceEntries",
                columns: new[] { "CustomerBalanceId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CashSessions_BusinessDate_ClosedAt",
                table: "CashSessions",
                columns: new[] { "BusinessDate", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CashSessions_ClosedAt",
                table: "CashSessions",
                column: "ClosedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_PaidAt",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_SupplierBalanceEntries_SupplierBalanceId_OccurredAt",
                table: "SupplierBalanceEntries");

            migrationBuilder.DropIndex(
                name: "IX_Sales_Status_SoldAt",
                table: "Sales");

            migrationBuilder.DropIndex(
                name: "IX_Purchases_SupplierId_Status_ReceivedAt",
                table: "Purchases");

            migrationBuilder.DropIndex(
                name: "IX_Payments_PaidAt",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_InventoryMovements_OccurredAt",
                table: "InventoryMovements");

            migrationBuilder.DropIndex(
                name: "IX_InventoryMovements_ProductId_OccurredAt",
                table: "InventoryMovements");

            migrationBuilder.DropIndex(
                name: "IX_InventoryMovements_StockLocationId_OccurredAt",
                table: "InventoryMovements");

            migrationBuilder.DropIndex(
                name: "IX_CustomerBalanceEntries_CustomerBalanceId_OccurredAt",
                table: "CustomerBalanceEntries");

            migrationBuilder.DropIndex(
                name: "IX_CashSessions_BusinessDate_ClosedAt",
                table: "CashSessions");

            migrationBuilder.DropIndex(
                name: "IX_CashSessions_ClosedAt",
                table: "CashSessions");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierBalanceEntries_SupplierBalanceId",
                table: "SupplierBalanceEntries",
                column: "SupplierBalanceId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovements_ProductId",
                table: "InventoryMovements",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerBalanceEntries_CustomerBalanceId",
                table: "CustomerBalanceEntries",
                column: "CustomerBalanceId");

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_CashDrawerId_OccurredAt",
                table: "CashMovements",
                columns: new[] { "CashDrawerId", "OccurredAt" });
        }
    }
}
