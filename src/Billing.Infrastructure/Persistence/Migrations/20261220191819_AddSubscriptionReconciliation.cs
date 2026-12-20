using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "StripeWebhookEvents",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAt",
                table: "StripeWebhookEvents",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessedAt",
                table: "StripeWebhookEvents",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProcessingState",
                table: "StripeWebhookEvents",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SubscriptionSnapshots",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Status = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CancelAtPeriodEnd = table.Column<bool>(type: "bit", nullable: false),
                    CancelAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CanceledAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TrialEnd = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RefreshedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastEventReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionSnapshots", x => x.Reference);
                    table.ForeignKey(
                        name: "FK_SubscriptionSnapshots_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubscriptionSnapshots_StripeWebhookEvents_LastEventReference",
                        column: x => x.LastEventReference,
                        principalTable: "StripeWebhookEvents",
                        principalColumn: "Reference",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StripeWebhookEvents_ProcessingState_NextAttemptAt_ReceivedAt",
                table: "StripeWebhookEvents",
                columns: new[] { "ProcessingState", "NextAttemptAt", "ReceivedAt" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StripeWebhookEvents_AttemptCount",
                table: "StripeWebhookEvents",
                sql: "[AttemptCount] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StripeWebhookEvents_ProcessingState",
                table: "StripeWebhookEvents",
                sql: "([ProcessingState] IS NULL AND [ProcessedAt] IS NULL) OR ([ProcessingState] = 'processed' AND [ProcessedAt] IS NOT NULL AND [NextAttemptAt] IS NULL) OR ([ProcessingState] = 'failed' AND [ProcessedAt] IS NULL AND [NextAttemptAt] IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionSnapshots_BillingAccountId",
                table: "SubscriptionSnapshots",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionSnapshots_LastEventReference",
                table: "SubscriptionSnapshots",
                column: "LastEventReference");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SubscriptionSnapshots");

            migrationBuilder.DropIndex(
                name: "IX_StripeWebhookEvents_ProcessingState_NextAttemptAt_ReceivedAt",
                table: "StripeWebhookEvents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StripeWebhookEvents_AttemptCount",
                table: "StripeWebhookEvents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StripeWebhookEvents_ProcessingState",
                table: "StripeWebhookEvents");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "StripeWebhookEvents");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "StripeWebhookEvents");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                table: "StripeWebhookEvents");

            migrationBuilder.DropColumn(
                name: "ProcessingState",
                table: "StripeWebhookEvents");
        }
    }
}
