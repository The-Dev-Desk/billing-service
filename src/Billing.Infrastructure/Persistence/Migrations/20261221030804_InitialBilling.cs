using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Billing.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillingAccounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AuthorityOrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingAccounts", x => x.Id);
                    table.CheckConstraint("CK_BillingAccounts_AuthorityOrganizationId_NotEmpty", "[AuthorityOrganizationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_BillingAccounts_CustomerReference_Trimmed", "[CustomerReference] IS NULL OR (LEN([CustomerReference]) > 0 AND DATALENGTH([CustomerReference]) = DATALENGTH(LTRIM(RTRIM([CustomerReference]))))");
                    table.CheckConstraint("CK_BillingAccounts_Id_NotEmpty", "[Id] <> '00000000-0000-0000-0000-000000000000'");
                });

            migrationBuilder.CreateTable(
                name: "StripeWebhookEvents",
                columns: table => new
                {
                    Reference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    EventType = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProcessingState = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastFailureCategory = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StripeWebhookEvents", x => x.Reference);
                    table.CheckConstraint("CK_StripeWebhookEvents_AttemptCount", "[AttemptCount] >= 0");
                    table.CheckConstraint("CK_StripeWebhookEvents_ProcessingState", "([ProcessingState] IS NULL AND [ProcessedAt] IS NULL) OR ([ProcessingState] = 'processed' AND [ProcessedAt] IS NOT NULL AND [NextAttemptAt] IS NULL) OR ([ProcessingState] = 'failed' AND [ProcessedAt] IS NULL AND [NextAttemptAt] IS NULL)");
                    table.CheckConstraint("CK_StripeWebhookEvents_Reference_Trimmed", "LEN([Reference]) > 0 AND DATALENGTH([Reference]) = DATALENGTH(LTRIM(RTRIM([Reference])))");
                });

            migrationBuilder.CreateTable(
                name: "BillingOrganizations",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingOrganizations", x => x.OrganizationId);
                    table.CheckConstraint("CK_BillingOrganizations_OrganizationId_NotEmpty", "[OrganizationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_BillingOrganizations_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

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

            migrationBuilder.CreateTable(
                name: "RetiredCheckouts",
                columns: table => new
                {
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestData = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SessionReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RetiredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetiredCheckouts", x => new { x.BillingAccountId, x.OperationId });
                    table.CheckConstraint("CK_RetiredCheckouts_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.ForeignKey(
                        name: "FK_RetiredCheckouts_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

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
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ObservedHasPendingUpdate = table.Column<bool>(type: "bit", nullable: true),
                    ObservedPendingUpdateExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ObservedPendingMarkerMatches = table.Column<bool>(type: "bit", nullable: true),
                    ObservedLatestInvoiceReported = table.Column<bool>(type: "bit", nullable: false),
                    ObservedLatestInvoiceReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionChangeOperations", x => new { x.BillingAccountId, x.OperationId });
                    table.CheckConstraint("CK_SubscriptionChangeOperations_LeasePair", "([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL) OR ([LeaseId] IS NOT NULL AND [LeaseExpiresAt] IS NOT NULL)");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_Observation", "([SubmittedAt] IS NOT NULL OR ([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL AND [ObservedLatestInvoiceReported] = 0 AND [ObservedLatestInvoiceReference] IS NULL)) AND (([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 0 AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1 AND [ObservedPendingUpdateExpiresAt] IS NOT NULL)) AND ([ObservedLatestInvoiceReported] = 1 OR [ObservedLatestInvoiceReference] IS NULL)");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_PendingMarker", "[ObservedPendingMarkerMatches] IS NULL OR ([SubmittedAt] IS NOT NULL AND [ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1)");
                    table.CheckConstraint("CK_SubscriptionChangeOperations_Submission", "[SubmittedAt] IS NULL OR ([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL)");
                    table.ForeignKey(
                        name: "FK_SubscriptionChangeOperations_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CheckoutCompletions",
                columns: table => new
                {
                    SessionReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    BillingAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SubscriptionReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    OperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestData = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    PaymentStatus = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RefreshedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastEventReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckoutCompletions", x => x.SessionReference);
                    table.CheckConstraint("CK_CheckoutCompletions_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
                    table.CheckConstraint("CK_CheckoutCompletions_PaymentStatus", "([PaymentStatus] = N'paid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'paid')) OR ([PaymentStatus] = N'unpaid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'unpaid')) OR ([PaymentStatus] = N'no_payment_required' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'no_payment_required'))");
                    table.ForeignKey(
                        name: "FK_CheckoutCompletions_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CheckoutCompletions_StripeWebhookEvents_LastEventReference",
                        column: x => x.LastEventReference,
                        principalTable: "StripeWebhookEvents",
                        principalColumn: "Reference",
                        onDelete: ReferentialAction.Restrict);
                });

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

            migrationBuilder.CreateTable(
                name: "RefundSnapshots",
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
                    RefreshedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastEventReference = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RefundSnapshots", x => x.Reference);
                    table.CheckConstraint("CK_RefundSnapshots_Amount", "[Amount] >= 0");
                    table.ForeignKey(
                        name: "FK_RefundSnapshots_BillingAccounts_BillingAccountId",
                        column: x => x.BillingAccountId,
                        principalTable: "BillingAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RefundSnapshots_StripeWebhookEvents_LastEventReference",
                        column: x => x.LastEventReference,
                        principalTable: "StripeWebhookEvents",
                        principalColumn: "Reference",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccounts_AuthorityOrganizationId",
                table: "BillingAccounts",
                column: "AuthorityOrganizationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccounts_CustomerReference",
                table: "BillingAccounts",
                column: "CustomerReference",
                unique: true,
                filter: "[CustomerReference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BillingOrganizations_BillingAccountId",
                table: "BillingOrganizations",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutCompletions_BillingAccountId_OperationId",
                table: "CheckoutCompletions",
                columns: new[] { "BillingAccountId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutCompletions_LastEventReference",
                table: "CheckoutCompletions",
                column: "LastEventReference");

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutCompletions_SubscriptionReference",
                table: "CheckoutCompletions",
                column: "SubscriptionReference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DisputeSnapshots_BillingAccountId",
                table: "DisputeSnapshots",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_DisputeSnapshots_LastEventReference",
                table: "DisputeSnapshots",
                column: "LastEventReference");

            migrationBuilder.CreateIndex(
                name: "IX_RefundSnapshots_BillingAccountId",
                table: "RefundSnapshots",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_RefundSnapshots_LastEventReference",
                table: "RefundSnapshots",
                column: "LastEventReference");

            migrationBuilder.CreateIndex(
                name: "IX_RetiredCheckouts_BillingAccountId_SessionReference",
                table: "RetiredCheckouts",
                columns: new[] { "BillingAccountId", "SessionReference" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StripeWebhookEvents_ProcessingState_NextAttemptAt_ReceivedAt",
                table: "StripeWebhookEvents",
                columns: new[] { "ProcessingState", "NextAttemptAt", "ReceivedAt" });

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
                name: "BillingOrganizations");

            migrationBuilder.DropTable(
                name: "CheckoutCompletions");

            migrationBuilder.DropTable(
                name: "DisputeSnapshots");

            migrationBuilder.DropTable(
                name: "ExternalOperations");

            migrationBuilder.DropTable(
                name: "RefundSnapshots");

            migrationBuilder.DropTable(
                name: "RetiredCheckouts");

            migrationBuilder.DropTable(
                name: "SubscriptionChangeOperations");

            migrationBuilder.DropTable(
                name: "StripeWebhookEvents");

            migrationBuilder.DropTable(
                name: "BillingAccounts");
        }
    }
}
