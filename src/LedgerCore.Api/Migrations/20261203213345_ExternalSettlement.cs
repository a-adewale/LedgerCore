using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerCore.Api.Migrations
{
    /// <inheritdoc />
    public partial class ExternalSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SettlementReference",
                table: "Payments",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_SettlementReference",
                table: "Payments",
                column: "SettlementReference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_SettlementReference",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "SettlementReference",
                table: "Payments");
        }
    }
}
