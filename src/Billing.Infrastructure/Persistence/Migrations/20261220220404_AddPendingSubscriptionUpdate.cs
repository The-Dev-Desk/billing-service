using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPendingSubscriptionUpdate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasPendingUpdate",
                table: "SubscriptionSnapshots",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PendingUpdateExpiresAt",
                table: "SubscriptionSnapshots",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubscriptionSnapshots_PendingUpdate",
                table: "SubscriptionSnapshots",
                sql: "([HasPendingUpdate] IS NOT NULL AND [HasPendingUpdate] = 1 AND [PendingUpdateExpiresAt] IS NOT NULL) OR (([HasPendingUpdate] IS NULL OR [HasPendingUpdate] = 0) AND [PendingUpdateExpiresAt] IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SubscriptionSnapshots_PendingUpdate",
                table: "SubscriptionSnapshots");

            migrationBuilder.DropColumn(
                name: "HasPendingUpdate",
                table: "SubscriptionSnapshots");

            migrationBuilder.DropColumn(
                name: "PendingUpdateExpiresAt",
                table: "SubscriptionSnapshots");
        }
    }
}
