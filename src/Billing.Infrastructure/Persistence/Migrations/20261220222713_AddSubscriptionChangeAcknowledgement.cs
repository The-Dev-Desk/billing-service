using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionChangeAcknowledgement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ObservedHasPendingUpdate",
                table: "SubscriptionChangeOperations",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ObservedLatestInvoiceReference",
                table: "SubscriptionChangeOperations",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<bool>(
                name: "ObservedLatestInvoiceReported",
                table: "SubscriptionChangeOperations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ObservedPendingUpdateExpiresAt",
                table: "SubscriptionChangeOperations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubscriptionChangeOperations_Observation",
                table: "SubscriptionChangeOperations",
                sql: "([SubmittedAt] IS NOT NULL OR ([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL AND [ObservedLatestInvoiceReported] = 0 AND [ObservedLatestInvoiceReference] IS NULL)) AND (([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 0 AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1 AND [ObservedPendingUpdateExpiresAt] IS NOT NULL)) AND ([ObservedLatestInvoiceReported] = 1 OR [ObservedLatestInvoiceReference] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SubscriptionChangeOperations_Observation",
                table: "SubscriptionChangeOperations");

            migrationBuilder.DropColumn(
                name: "ObservedHasPendingUpdate",
                table: "SubscriptionChangeOperations");

            migrationBuilder.DropColumn(
                name: "ObservedLatestInvoiceReference",
                table: "SubscriptionChangeOperations");

            migrationBuilder.DropColumn(
                name: "ObservedLatestInvoiceReported",
                table: "SubscriptionChangeOperations");

            migrationBuilder.DropColumn(
                name: "ObservedPendingUpdateExpiresAt",
                table: "SubscriptionChangeOperations");
        }
    }
}
