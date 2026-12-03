using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AccountDocumentsAndNoticeTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ProductId",
                table: "Notifications",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WarehouseId",
                table: "Notifications",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AccountDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    Number = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(28,6)", precision: 28, scale: 6, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountDocuments", x => x.Id);
                    table.CheckConstraint("CK_AccountDocument_Valid", "[Kind] IN (0, 1) AND [Amount] <> 0");
                    table.ForeignKey(
                        name: "FK_AccountDocuments_Partners_PartnerId",
                        column: x => x.PartnerId,
                        principalTable: "Partners",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AccountDocuments_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_ProductId",
                table: "Notifications",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_Notifications_WarehouseId",
                table: "Notifications",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountDocuments_ActorId",
                table: "AccountDocuments",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountDocuments_Number",
                table: "AccountDocuments",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountDocuments_PartnerId_Currency",
                table: "AccountDocuments",
                columns: new[] { "PartnerId", "Currency" },
                unique: true,
                filter: "[Kind] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AccountDocuments_PartnerId_Currency_CreatedAtUtc",
                table: "AccountDocuments",
                columns: new[] { "PartnerId", "Currency", "CreatedAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Products_ProductId",
                table: "Notifications",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Notifications_Warehouses_WarehouseId",
                table: "Notifications",
                column: "WarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.Sql("""
                EXEC(N'CREATE VIEW dbo.AccountActivity AS
                    SELECT l.Id AS EntryId, l.PartnerId, l.Currency, o.Number, p.Kind, l.CreatedAtUtc, l.Amount
                    FROM dbo.Ledger AS l
                    JOIN dbo.Postings AS p ON p.Id = l.PostingId
                    JOIN dbo.Orders AS o ON o.Id = l.OrderId
                    UNION ALL
                    SELECT a.Id, a.PartnerId, a.Currency, a.Number,
                        CASE a.Kind WHEN 0 THEN 7 ELSE 8 END, a.CreatedAtUtc, a.Amount
                    FROM dbo.AccountDocuments AS a;');
                IF DATABASE_PRINCIPAL_ID(N'StockFlowRuntime') IS NOT NULL
                BEGIN
                    GRANT SELECT, INSERT ON dbo.AccountDocuments TO StockFlowRuntime;
                    GRANT SELECT ON dbo.AccountActivity TO StockFlowRuntime;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW dbo.AccountActivity;");

            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Products_ProductId",
                table: "Notifications");

            migrationBuilder.DropForeignKey(
                name: "FK_Notifications_Warehouses_WarehouseId",
                table: "Notifications");

            migrationBuilder.DropTable(
                name: "AccountDocuments");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_ProductId",
                table: "Notifications");

            migrationBuilder.DropIndex(
                name: "IX_Notifications_WarehouseId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "WarehouseId",
                table: "Notifications");
        }
    }
}
