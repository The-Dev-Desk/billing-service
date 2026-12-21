using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSeatAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BillingOrganizations_BillingAccountId",
                table: "BillingOrganizations");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_CheckoutCompletions_BillingAccountId_SessionReference",
                table: "CheckoutCompletions",
                columns: new[] { "BillingAccountId", "SessionReference" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_BillingOrganizations_BillingAccountId_OrganizationId",
                table: "BillingOrganizations",
                columns: new[] { "BillingAccountId", "OrganizationId" });

            migrationBuilder.CreateTable(
                name: "SeatAssignments",
                columns: table => new
                {
                    SessionReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ModuleCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AssignedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatAssignments", x => new { x.SessionReference, x.OrganizationId, x.ModuleCode, x.UserId });
                    table.CheckConstraint("CK_SeatAssignments_BillingAccountId_NotEmpty", "[BillingAccountId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_SeatAssignments_ModuleCode_Trimmed", "LEN([ModuleCode]) > 0 AND DATALENGTH([ModuleCode]) = DATALENGTH(LTRIM(RTRIM([ModuleCode])))");
                    table.CheckConstraint("CK_SeatAssignments_OrganizationId_NotEmpty", "[OrganizationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_SeatAssignments_UserId_NotEmpty", "[UserId] <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_SeatAssignments_BillingOrganizations_BillingAccountId_OrganizationId",
                        columns: x => new { x.BillingAccountId, x.OrganizationId },
                        principalTable: "BillingOrganizations",
                        principalColumns: new[] { "BillingAccountId", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SeatAssignments_CheckoutCompletions_BillingAccountId_SessionReference",
                        columns: x => new { x.BillingAccountId, x.SessionReference },
                        principalTable: "CheckoutCompletions",
                        principalColumns: new[] { "BillingAccountId", "SessionReference" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SeatAssignments_BillingAccountId_OrganizationId",
                table: "SeatAssignments",
                columns: new[] { "BillingAccountId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_SeatAssignments_BillingAccountId_SessionReference",
                table: "SeatAssignments",
                columns: new[] { "BillingAccountId", "SessionReference" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SeatAssignments");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_CheckoutCompletions_BillingAccountId_SessionReference",
                table: "CheckoutCompletions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_BillingOrganizations_BillingAccountId_OrganizationId",
                table: "BillingOrganizations");

            migrationBuilder.CreateIndex(
                name: "IX_BillingOrganizations_BillingAccountId",
                table: "BillingOrganizations",
                column: "BillingAccountId");
        }
    }
}
