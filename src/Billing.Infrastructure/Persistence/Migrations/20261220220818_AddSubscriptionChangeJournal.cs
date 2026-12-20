using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionChangeJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SubscriptionChangeOperations",
                columns: table => new
                {
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubscriptionReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RequestData = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionChangeOperations", x => new { x.BillingAccountId, x.OperationId });
                    table.CheckConstraint("CK_SubscriptionChangeOperations_LeasePair", "([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL) OR ([LeaseId] IS NOT NULL AND [LeaseExpiresAt] IS NOT NULL)");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_Submission", "[SubmittedAt] IS NULL OR ([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL)");
                    table.ForeignKey(
                        name: "FK_SubscriptionChangeOperations_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionChangeOperations_SubscriptionReference",
                table: "SubscriptionChangeOperations",
                column: "SubscriptionReference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SubscriptionChangeOperations");
        }
    }
}
