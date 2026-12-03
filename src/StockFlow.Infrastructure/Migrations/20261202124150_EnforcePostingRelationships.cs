using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StockFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EnforcePostingRelationships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Orders_OrderId",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Partners_PartnerId",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Postings_PostingId",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_OrderLines_OrderLineId",
                table: "PostingLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_PostingLines_OriginalLineId",
                table: "PostingLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_Postings_PostingId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_OrderLineId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_OriginalLineId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_PostingId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_Ledger_OrderId",
                table: "Ledger");

            migrationBuilder.AddColumn<Guid>(
                name: "ReversesPostingId",
                table: "Postings",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrderId",
                table: "PostingLines",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Defer column binding until the preceding ALTER TABLE has run in an idempotent SQL batch.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE line SET OrderId = posting.OrderId
                    FROM dbo.PostingLines AS line
                    INNER JOIN dbo.Postings AS posting ON posting.Id = line.PostingId;');
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Currency",
                table: "Orders",
                type: "varchar(3)",
                unicode: false,
                maxLength: 3,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500);

            migrationBuilder.AlterColumn<string>(
                name: "Currency",
                table: "Ledger",
                type: "varchar(3)",
                unicode: false,
                maxLength: 3,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Postings_Id_OrderId",
                table: "Postings",
                columns: new[] { "Id", "OrderId" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_PostingLines_Id_OrderLineId_OrderId",
                table: "PostingLines",
                columns: new[] { "Id", "OrderLineId", "OrderId" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Orders_Id_PartnerId_Currency",
                table: "Orders",
                columns: new[] { "Id", "PartnerId", "Currency" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_OrderLines_Id_OrderId",
                table: "OrderLines",
                columns: new[] { "Id", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_Type_CreatedAtUtc",
                table: "StockMovements",
                columns: new[] { "Type", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Postings_ReversesPostingId",
                table: "Postings",
                column: "ReversesPostingId",
                unique: true,
                filter: "[ReversesPostingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Postings_ReversesPostingId_OrderId",
                table: "Postings",
                columns: new[] { "ReversesPostingId", "OrderId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Posting_Amount",
                table: "Postings",
                sql: "[Amount] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_OrderLineId_OrderId",
                table: "PostingLines",
                columns: new[] { "OrderLineId", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_OriginalLineId_OrderLineId_OrderId",
                table: "PostingLines",
                columns: new[] { "OriginalLineId", "OrderLineId", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_PostingId_OrderId",
                table: "PostingLines",
                columns: new[] { "PostingId", "OrderId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_PostingLine_Amount",
                table: "PostingLines",
                sql: "[Quantity] > 0 AND [UnitCost] >= 0 AND [Net] >= 0 AND [Tax] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Ledger_OrderId_PartnerId_Currency",
                table: "Ledger",
                columns: new[] { "OrderId", "PartnerId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_Ledger_PostingId_OrderId",
                table: "Ledger",
                columns: new[] { "PostingId", "OrderId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Orders_OrderId_PartnerId_Currency",
                table: "Ledger",
                columns: new[] { "OrderId", "PartnerId", "Currency" },
                principalTable: "Orders",
                principalColumns: new[] { "Id", "PartnerId", "Currency" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Postings_PostingId_OrderId",
                table: "Ledger",
                columns: new[] { "PostingId", "OrderId" },
                principalTable: "Postings",
                principalColumns: new[] { "Id", "OrderId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_OrderLines_OrderLineId_OrderId",
                table: "PostingLines",
                columns: new[] { "OrderLineId", "OrderId" },
                principalTable: "OrderLines",
                principalColumns: new[] { "Id", "OrderId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_PostingLines_OriginalLineId_OrderLineId_OrderId",
                table: "PostingLines",
                columns: new[] { "OriginalLineId", "OrderLineId", "OrderId" },
                principalTable: "PostingLines",
                principalColumns: new[] { "Id", "OrderLineId", "OrderId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_Postings_PostingId_OrderId",
                table: "PostingLines",
                columns: new[] { "PostingId", "OrderId" },
                principalTable: "Postings",
                principalColumns: new[] { "Id", "OrderId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Postings_Postings_ReversesPostingId_OrderId",
                table: "Postings",
                columns: new[] { "ReversesPostingId", "OrderId" },
                principalTable: "Postings",
                principalColumns: new[] { "Id", "OrderId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Orders_OrderId_PartnerId_Currency",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_Ledger_Postings_PostingId_OrderId",
                table: "Ledger");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_OrderLines_OrderLineId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_PostingLines_OriginalLineId_OrderLineId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropForeignKey(
                name: "FK_PostingLines_Postings_PostingId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropForeignKey(
                name: "FK_Postings_Postings_ReversesPostingId_OrderId",
                table: "Postings");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_Type_CreatedAtUtc",
                table: "StockMovements");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Postings_Id_OrderId",
                table: "Postings");

            migrationBuilder.DropIndex(
                name: "IX_Postings_ReversesPostingId",
                table: "Postings");

            migrationBuilder.DropIndex(
                name: "IX_Postings_ReversesPostingId_OrderId",
                table: "Postings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Posting_Amount",
                table: "Postings");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_PostingLines_Id_OrderLineId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_OrderLineId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_OriginalLineId_OrderLineId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropIndex(
                name: "IX_PostingLines_PostingId_OrderId",
                table: "PostingLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PostingLine_Amount",
                table: "PostingLines");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Orders_Id_PartnerId_Currency",
                table: "Orders");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_OrderLines_Id_OrderId",
                table: "OrderLines");

            migrationBuilder.DropIndex(
                name: "IX_Ledger_OrderId_PartnerId_Currency",
                table: "Ledger");

            migrationBuilder.DropIndex(
                name: "IX_Ledger_PostingId_OrderId",
                table: "Ledger");

            migrationBuilder.DropColumn(
                name: "ReversesPostingId",
                table: "Postings");

            migrationBuilder.DropColumn(
                name: "OrderId",
                table: "PostingLines");

            migrationBuilder.AlterColumn<string>(
                name: "Currency",
                table: "Orders",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(3)",
                oldUnicode: false,
                oldMaxLength: 3);

            migrationBuilder.AlterColumn<string>(
                name: "Currency",
                table: "Ledger",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(3)",
                oldUnicode: false,
                oldMaxLength: 3);

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_OrderLineId",
                table: "PostingLines",
                column: "OrderLineId");

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_OriginalLineId",
                table: "PostingLines",
                column: "OriginalLineId");

            migrationBuilder.CreateIndex(
                name: "IX_PostingLines_PostingId",
                table: "PostingLines",
                column: "PostingId");

            migrationBuilder.CreateIndex(
                name: "IX_Ledger_OrderId",
                table: "Ledger",
                column: "OrderId");

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Orders_OrderId",
                table: "Ledger",
                column: "OrderId",
                principalTable: "Orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Partners_PartnerId",
                table: "Ledger",
                column: "PartnerId",
                principalTable: "Partners",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Ledger_Postings_PostingId",
                table: "Ledger",
                column: "PostingId",
                principalTable: "Postings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_OrderLines_OrderLineId",
                table: "PostingLines",
                column: "OrderLineId",
                principalTable: "OrderLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_PostingLines_OriginalLineId",
                table: "PostingLines",
                column: "OriginalLineId",
                principalTable: "PostingLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PostingLines_Postings_PostingId",
                table: "PostingLines",
                column: "PostingId",
                principalTable: "Postings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
