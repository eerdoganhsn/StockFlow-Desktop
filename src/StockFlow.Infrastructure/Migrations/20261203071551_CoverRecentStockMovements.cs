using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CoverRecentStockMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CreatedAtUtc_Id",
                table: "StockMovements",
                columns: new[] { "CreatedAtUtc", "Id" },
                descending: new[] { true, false })
                .Annotation("SqlServer:Include", new[] { "ProductId", "WarehouseId", "Quantity", "Type" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockMovements_CreatedAtUtc_Id",
                table: "StockMovements");
        }
    }
}
