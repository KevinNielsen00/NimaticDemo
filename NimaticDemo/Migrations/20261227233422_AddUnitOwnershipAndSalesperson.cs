using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations
{
    /// <inheritdoc />
    public partial class AddUnitOwnershipAndSalesperson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Units_Accounts_AccountId",
                table: "Units");

            migrationBuilder.AddColumn<Guid>(
                name: "DealerId",
                table: "Units",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalespersonAccountId",
                table: "Units",
                type: "uuid",
                nullable: true);

            // Infer the dealer only when the legacy account/customer links agree.
            // Do not change AccountId or CustomerId or invent a salesperson.
            // Ambiguous links remain null for administrative ownership review.
            migrationBuilder.Sql("""
                WITH legacy AS (
                    SELECT u."Id", u."AccountId", u."CustomerId",
                           a."Role", a."DealerId" AS account_dealer,
                           a."CustomerId" AS account_customer,
                           uc."DealerId" AS unit_customer_dealer,
                           ac."DealerId" AS account_customer_dealer
                    FROM "Units" u
                    LEFT JOIN "Accounts" a ON a."Id" = u."AccountId"
                    LEFT JOIN "Customers" uc ON uc."Id" = u."CustomerId"
                    LEFT JOIN "Customers" ac ON ac."Id" = a."CustomerId"
                ), resolved AS (
                    SELECT "Id", CASE
                        WHEN "CustomerId" IS NOT NULL AND (
                            "AccountId" IS NULL OR "Role" = 'Admin'
                            OR ("Role" = 'Dealer'
                                AND account_dealer = unit_customer_dealer
                                AND (account_customer IS NULL OR account_customer = "CustomerId"))
                            OR ("Role" = 'Customer'
                                AND (account_customer = "CustomerId"
                                    OR (account_customer IS NULL AND account_dealer = unit_customer_dealer))
                                AND (account_dealer IS NULL OR account_dealer = unit_customer_dealer))
                        ) THEN unit_customer_dealer
                        WHEN "CustomerId" IS NULL AND "Role" = 'Dealer'
                             AND account_customer IS NULL THEN account_dealer
                        WHEN "CustomerId" IS NULL AND "Role" = 'Customer'
                             AND account_customer IS NOT NULL
                             AND (account_dealer IS NULL OR account_dealer = account_customer_dealer)
                        THEN account_customer_dealer
                        ELSE NULL
                    END AS dealer_id
                    FROM legacy
                )
                UPDATE "Units" u
                SET "DealerId" = r.dealer_id
                FROM resolved r
                WHERE u."Id" = r."Id" AND r.dealer_id IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Units_DealerId",
                table: "Units",
                column: "DealerId");

            migrationBuilder.CreateIndex(
                name: "IX_Units_SalespersonAccountId",
                table: "Units",
                column: "SalespersonAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_Units_Accounts_AccountId",
                table: "Units",
                column: "AccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Units_Accounts_SalespersonAccountId",
                table: "Units",
                column: "SalespersonAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Units_Dealers_DealerId",
                table: "Units",
                column: "DealerId",
                principalTable: "Dealers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Units_Accounts_AccountId",
                table: "Units");

            migrationBuilder.DropForeignKey(
                name: "FK_Units_Accounts_SalespersonAccountId",
                table: "Units");

            migrationBuilder.DropForeignKey(
                name: "FK_Units_Dealers_DealerId",
                table: "Units");

            migrationBuilder.DropIndex(
                name: "IX_Units_DealerId",
                table: "Units");

            migrationBuilder.DropIndex(
                name: "IX_Units_SalespersonAccountId",
                table: "Units");

            migrationBuilder.DropColumn(
                name: "DealerId",
                table: "Units");

            migrationBuilder.DropColumn(
                name: "SalespersonAccountId",
                table: "Units");

            migrationBuilder.AddForeignKey(
                name: "FK_Units_Accounts_AccountId",
                table: "Units",
                column: "AccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
