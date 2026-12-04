using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LedgerCore.Api.Migrations
{
    /// <inheritdoc />
    public partial class PaystackNairaFunding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Accounts_OwnerId",
                table: "Accounts");

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "Payments",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "Accounts",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.CreateTable(
                name: "PaystackFundings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    CheckoutUrl = table.Column<string>(type: "text", nullable: true),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Live = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaystackFundings", x => x.Id);
                    table.CheckConstraint("paystack_amount", "\"Amount\" BETWEEN 1 AND 9000000000000000");
                    table.ForeignKey(
                        name: "FK_PaystackFundings_Members_MemberId",
                        column: x => x.MemberId,
                        principalTable: "Members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaystackFundings_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "payment_currency",
                table: "Payments",
                sql: "\"Currency\" IN ('USD', 'NGN')");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_OwnerId_Currency",
                table: "Accounts",
                columns: new[] { "OwnerId", "Currency" },
                unique: true,
                filter: "\"Currency\" = 'NGN' AND \"OwnerId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "account_currency",
                table: "Accounts",
                sql: "\"Currency\" IN ('USD', 'NGN')");

            migrationBuilder.CreateIndex(
                name: "IX_PaystackFundings_MemberId_RequestId",
                table: "PaystackFundings",
                columns: new[] { "MemberId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaystackFundings_PaymentId",
                table: "PaystackFundings",
                column: "PaymentId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PaystackFundings");

            migrationBuilder.DropCheckConstraint(
                name: "payment_currency",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Accounts_OwnerId_Currency",
                table: "Accounts");

            migrationBuilder.DropCheckConstraint(
                name: "account_currency",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "Accounts");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_OwnerId",
                table: "Accounts",
                column: "OwnerId");
        }
    }
}
