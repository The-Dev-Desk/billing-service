using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDisputeReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DisputeSnapshots",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ChargeReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    PaymentIntentReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Status = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EvidenceDueUnixSeconds = table.Column<long>(type: "bigint", nullable: true),
                    RefreshedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastEventReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DisputeSnapshots", x => x.Reference);
                    table.CheckConstraint("CK_DisputeSnapshots_Amount", "[Amount] >= 0");
                    table.CheckConstraint("CK_DisputeSnapshots_EvidenceDue", "[EvidenceDueUnixSeconds] IS NULL OR [EvidenceDueUnixSeconds] BETWEEN 0 AND 253402300799");
                    table.ForeignKey(
                        name: "FK_DisputeSnapshots_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DisputeSnapshots_StripeWebhookEvents_LastEventReference",
                        column: x => x.LastEventReference,
                        principalTable: "StripeWebhookEvents",
                        principalColumn: "Reference",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DisputeSnapshots_BillingAccountId",
                table: "DisputeSnapshots",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_DisputeSnapshots_LastEventReference",
                table: "DisputeSnapshots",
                column: "LastEventReference");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DisputeSnapshots");
        }
    }
}
