using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckoutPaymentStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PaymentStatus",
                table: "CheckoutCompletions",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CheckoutCompletions_PaymentStatus",
                table: "CheckoutCompletions",
                sql: "[PaymentStatus] IS NULL OR ([PaymentStatus] = N'paid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'paid')) OR ([PaymentStatus] = N'unpaid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'unpaid')) OR ([PaymentStatus] = N'no_payment_required' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'no_payment_required'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CheckoutCompletions_PaymentStatus",
                table: "CheckoutCompletions");

            migrationBuilder.DropColumn(
                name: "PaymentStatus",
                table: "CheckoutCompletions");
        }
    }
}
