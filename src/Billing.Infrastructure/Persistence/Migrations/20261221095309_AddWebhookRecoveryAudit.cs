using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWebhookRecoveryAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StripeWebhookRecoveryAudits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EventReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EventType = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    Projection = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    PreviousAttemptCount = table.Column<int>(type: "int", nullable: false),
                    PreviousFailureCategory = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    OriginalLogin = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    DatabasePrincipal = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RecoveredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StripeWebhookRecoveryAudits", x => x.Id);
                    table.CheckConstraint("CK_StripeWebhookRecoveryAudits_PreviousAttemptCount", "[PreviousAttemptCount] >= 0");
                    table.CheckConstraint("CK_StripeWebhookRecoveryAudits_Reason", "LEN(LTRIM(RTRIM([Reason]))) > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_StripeWebhookRecoveryAudits_EventReference_RecoveredAt",
                table: "StripeWebhookRecoveryAudits",
                columns: new[] { "EventReference", "RecoveredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StripeWebhookRecoveryAudits");
        }
    }
}
