using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillingAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingAccounts", x => x.Id);
                    table.CheckConstraint("CK_BillingAccounts_CustomerReference_Trimmed", "[CustomerReference] IS NULL OR (LEN([CustomerReference]) > 0 AND DATALENGTH([CustomerReference]) = DATALENGTH(LTRIM(RTRIM([CustomerReference]))))");
                    table.CheckConstraint("CK_BillingAccounts_Id_NotEmpty", "[Id] <> '00000000-0000-0000-0000-000000000000'");
                });

            migrationBuilder.CreateTable(
                name: "BillingOrganizations",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingOrganizations", x => x.OrganizationId);
                    table.CheckConstraint("CK_BillingOrganizations_OrganizationId_NotEmpty", "[OrganizationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_BillingOrganizations_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccounts_CustomerReference",
                table: "BillingAccounts",
                column: "CustomerReference",
                unique: true,
                filter: "[CustomerReference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BillingOrganizations_BillingAccountId",
                table: "BillingOrganizations",
                column: "BillingAccountId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillingOrganizations");

            migrationBuilder.DropTable(
                name: "BillingAccounts");
        }
    }
}
