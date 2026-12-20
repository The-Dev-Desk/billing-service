using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalOperationJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalOperations",
                columns: table => new
                {
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestData = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResultReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    ResultUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalOperations", x => new { x.BillingAccountId, x.Kind });
                    table.CheckConstraint("CK_ExternalOperations_Kind", "[Kind] IN (1, 2)");
                    table.CheckConstraint("CK_ExternalOperations_LeasePair", "([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL) OR ([LeaseId] IS NOT NULL AND [LeaseExpiresAt] IS NOT NULL)");
                    table.CheckConstraint("CK_ExternalOperations_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_ExternalOperations_Result", "([ResultReference] IS NULL AND [ResultUrl] IS NULL) OR ([ResultReference] IS NOT NULL AND [LeaseId] IS NULL AND (([Kind] = 1 AND [ResultUrl] IS NULL) OR ([Kind] = 2 AND [ResultUrl] IS NOT NULL)))");
                    table.ForeignKey(
                        name: "FK_ExternalOperations_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalOperations");
        }
    }
}
