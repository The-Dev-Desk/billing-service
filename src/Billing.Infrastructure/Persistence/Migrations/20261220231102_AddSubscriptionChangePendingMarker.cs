using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionChangePendingMarker : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ObservedPendingMarkerMatches",
                table: "SubscriptionChangeOperations",
                type: "bit",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubscriptionChangeOperations_PendingMarker",
                table: "SubscriptionChangeOperations",
                sql: "[ObservedPendingMarkerMatches] IS NULL OR ([SubmittedAt] IS NOT NULL AND [ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SubscriptionChangeOperations_PendingMarker",
                table: "SubscriptionChangeOperations");

            migrationBuilder.DropColumn(
                name: "ObservedPendingMarkerMatches",
                table: "SubscriptionChangeOperations");
        }
    }
}
