using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingAccountAuthority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [BillingAccounts]) THROW 51000, 'Existing billing accounts require a reviewed authority backfill before this migration.', 1;");

            migrationBuilder.AddColumn<Guid>(
                name: "AuthorityOrganizationId",
                table: "BillingAccounts",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccounts_AuthorityOrganizationId",
                table: "BillingAccounts",
                column: "AuthorityOrganizationId",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_BillingAccounts_AuthorityOrganizationId_NotEmpty",
                table: "BillingAccounts",
                sql: "[AuthorityOrganizationId] <> '00000000-0000-0000-0000-000000000000'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BillingAccounts_AuthorityOrganizationId",
                table: "BillingAccounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BillingAccounts_AuthorityOrganizationId_NotEmpty",
                table: "BillingAccounts");

            migrationBuilder.DropColumn(
                name: "AuthorityOrganizationId",
                table: "BillingAccounts");
        }
    }
}
