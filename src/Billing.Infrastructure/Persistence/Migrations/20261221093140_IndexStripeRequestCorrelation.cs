using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexStripeRequestCorrelation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestIdempotencyKey",
                table: "StripeWebhookEvents",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true,
                computedColumnSql: "CONVERT(nvarchar(255), JSON_VALUE(CASE WHEN ISJSON([Payload]) = 1 THEN [Payload] ELSE N'{}' END, '$.request.idempotency_key'))",
                stored: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.CreateIndex(
                name: "IX_StripeWebhookEvents_EventType_RequestIdempotencyKey",
                table: "StripeWebhookEvents",
                columns: new[] { "EventType", "RequestIdempotencyKey" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StripeWebhookEvents_EventType_RequestIdempotencyKey",
                table: "StripeWebhookEvents");

            migrationBuilder.DropColumn(
                name: "RequestIdempotencyKey",
                table: "StripeWebhookEvents");
        }
    }
}
