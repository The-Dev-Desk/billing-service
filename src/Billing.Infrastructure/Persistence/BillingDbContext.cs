using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Maps the separate Billing database.</summary>
public sealed class BillingDbContext : DbContext
{
    /// <summary>Creates a context using explicitly configured database options.</summary>
    /// <param name="options">The database options.</param>
    public BillingDbContext(DbContextOptions<BillingDbContext> options) : base(options)
    {
    }

    /// <summary>Gets the persisted billing accounts.</summary>
    internal DbSet<BillingAccountRecord> BillingAccounts => Set<BillingAccountRecord>();

    /// <summary>Gets the organization-to-account mappings.</summary>
    internal DbSet<BillingOrganizationRecord> BillingOrganizations => Set<BillingOrganizationRecord>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var accounts = modelBuilder.Entity<BillingAccountRecord>();
        accounts.ToTable("BillingAccounts", table =>
        {
            table.HasCheckConstraint("CK_BillingAccounts_Id_NotEmpty", "[Id] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_BillingAccounts_AuthorityOrganizationId_NotEmpty", "[AuthorityOrganizationId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_BillingAccounts_CustomerReference_Trimmed",
                "[CustomerReference] IS NULL OR (LEN([CustomerReference]) > 0 AND DATALENGTH([CustomerReference]) = DATALENGTH(LTRIM(RTRIM([CustomerReference]))))");
        });
        accounts.HasKey(account => account.Id);
        accounts.Property(account => account.Id).ValueGeneratedNever();
        accounts.HasIndex(account => account.AuthorityOrganizationId).IsUnique();
        accounts.Property(account => account.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        accounts.HasIndex(account => account.CustomerReference).IsUnique().HasFilter("[CustomerReference] IS NOT NULL");
        accounts.Property(account => account.Version).IsRowVersion();

        var organizations = modelBuilder.Entity<BillingOrganizationRecord>();
        organizations.ToTable("BillingOrganizations", table => table.HasCheckConstraint("CK_BillingOrganizations_OrganizationId_NotEmpty",
            "[OrganizationId] <> '00000000-0000-0000-0000-000000000000'"));
        organizations.HasKey(organization => organization.OrganizationId);
        organizations.Property(organization => organization.OrganizationId).ValueGeneratedNever();
        organizations.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(organization => organization.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        var events = modelBuilder.Entity<StripeWebhookRecord>();
        events.ToTable("StripeWebhookEvents", table =>
        {
            table.HasCheckConstraint("CK_StripeWebhookEvents_Reference_Trimmed",
                "LEN([Reference]) > 0 AND DATALENGTH([Reference]) = DATALENGTH(LTRIM(RTRIM([Reference])))");
            table.HasCheckConstraint("CK_StripeWebhookEvents_ProcessingState",
                "([ProcessingState] IS NULL AND [ProcessedAt] IS NULL) OR ([ProcessingState] = 'processed' AND [ProcessedAt] IS NOT NULL AND [NextAttemptAt] IS NULL) OR ([ProcessingState] = 'failed' AND [ProcessedAt] IS NULL AND [NextAttemptAt] IS NULL)");
            table.HasCheckConstraint("CK_StripeWebhookEvents_AttemptCount", "[AttemptCount] >= 0");
        });
        events.HasKey(stripeEvent => stripeEvent.Reference);
        events.Property(stripeEvent => stripeEvent.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        events.Property(stripeEvent => stripeEvent.EventType).HasMaxLength(255).IsRequired();
        events.Property(stripeEvent => stripeEvent.Payload).IsRequired();
        events.Property(stripeEvent => stripeEvent.ProcessingState).HasMaxLength(16).IsUnicode(false);
        events.Property(stripeEvent => stripeEvent.LastFailureCategory).HasMaxLength(32).IsUnicode(false);
        events.HasIndex(stripeEvent => new { stripeEvent.ProcessingState, stripeEvent.NextAttemptAt, stripeEvent.ReceivedAt });

        var subscriptions = modelBuilder.Entity<SubscriptionSnapshotRecord>();
        subscriptions.ToTable("SubscriptionSnapshots", table => table.HasCheckConstraint("CK_SubscriptionSnapshots_PendingUpdate",
            "([HasPendingUpdate] IS NOT NULL AND [HasPendingUpdate] = 1 AND [PendingUpdateExpiresAt] IS NOT NULL) OR (([HasPendingUpdate] IS NULL OR [HasPendingUpdate] = 0) AND [PendingUpdateExpiresAt] IS NULL)"));
        subscriptions.HasKey(subscription => subscription.Reference);
        subscriptions.Property(subscription => subscription.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        subscriptions.Property(subscription => subscription.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        subscriptions.Property(subscription => subscription.Status).HasMaxLength(64).IsRequired();
        subscriptions.Property(subscription => subscription.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        subscriptions.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(subscription => subscription.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        subscriptions.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(subscription => subscription.LastEventReference)
            .OnDelete(DeleteBehavior.Restrict);

        var invoices = modelBuilder.Entity<InvoiceSnapshotRecord>();
        invoices.ToTable("InvoiceSnapshots", table => table.HasCheckConstraint("CK_InvoiceSnapshots_Amounts", "[AmountDue] >= 0 AND [AmountPaid] >= 0"));
        invoices.HasKey(invoice => invoice.Reference);
        invoices.Property(invoice => invoice.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        invoices.Property(invoice => invoice.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        invoices.Property(invoice => invoice.SubscriptionReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        invoices.Property(invoice => invoice.Status).HasMaxLength(64).IsRequired();
        invoices.Property(invoice => invoice.Currency).HasMaxLength(16).IsRequired();
        invoices.Property(invoice => invoice.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        invoices.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(invoice => invoice.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        invoices.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(invoice => invoice.LastEventReference)
            .OnDelete(DeleteBehavior.Restrict);

        var paymentIntents = modelBuilder.Entity<PaymentIntentSnapshotRecord>();
        paymentIntents.ToTable("PaymentIntentSnapshots", table => table.HasCheckConstraint("CK_PaymentIntentSnapshots_Amounts", "[Amount] >= 0 AND [AmountReceived] >= 0"));
        paymentIntents.HasKey(intent => intent.Reference);
        paymentIntents.Property(intent => intent.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        paymentIntents.Property(intent => intent.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        paymentIntents.Property(intent => intent.Status).HasMaxLength(64).IsRequired();
        paymentIntents.Property(intent => intent.Currency).HasMaxLength(16).IsRequired();
        paymentIntents.Property(intent => intent.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        paymentIntents.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(intent => intent.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        paymentIntents.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(intent => intent.LastEventReference)
            .OnDelete(DeleteBehavior.Restrict);

        var refunds = modelBuilder.Entity<RefundSnapshotRecord>();
        refunds.ToTable("RefundSnapshots", table => table.HasCheckConstraint("CK_RefundSnapshots_Amount", "[Amount] >= 0"));
        refunds.HasKey(refund => refund.Reference);
        refunds.Property(refund => refund.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        refunds.Property(refund => refund.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        refunds.Property(refund => refund.ChargeReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        refunds.Property(refund => refund.PaymentIntentReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        refunds.Property(refund => refund.Status).HasMaxLength(64).IsRequired();
        refunds.Property(refund => refund.Currency).HasMaxLength(16).IsRequired();
        refunds.Property(refund => refund.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        refunds.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(refund => refund.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        refunds.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(refund => refund.LastEventReference)
            .OnDelete(DeleteBehavior.Restrict);

        var disputes = modelBuilder.Entity<DisputeSnapshotRecord>();
        disputes.ToTable("DisputeSnapshots", table =>
        {
            table.HasCheckConstraint("CK_DisputeSnapshots_Amount", "[Amount] >= 0");
            table.HasCheckConstraint("CK_DisputeSnapshots_EvidenceDue", "[EvidenceDueUnixSeconds] IS NULL OR [EvidenceDueUnixSeconds] BETWEEN 0 AND 253402300799");
        });
        disputes.HasKey(dispute => dispute.Reference);
        disputes.Property(dispute => dispute.Reference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        disputes.Property(dispute => dispute.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        disputes.Property(dispute => dispute.ChargeReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        disputes.Property(dispute => dispute.PaymentIntentReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        disputes.Property(dispute => dispute.Status).HasMaxLength(64).IsRequired();
        disputes.Property(dispute => dispute.Currency).HasMaxLength(16).IsRequired();
        disputes.Property(dispute => dispute.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        disputes.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(dispute => dispute.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        disputes.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(dispute => dispute.LastEventReference)
            .OnDelete(DeleteBehavior.Restrict);

        var operations = modelBuilder.Entity<ExternalOperationRecord>();
        operations.ToTable("ExternalOperations", table =>
        {
            table.HasCheckConstraint("CK_ExternalOperations_Kind", "[Kind] IN (1, 2)");
            table.HasCheckConstraint("CK_ExternalOperations_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_ExternalOperations_LeasePair", "([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL) OR ([LeaseId] IS NOT NULL AND [LeaseExpiresAt] IS NOT NULL)");
            table.HasCheckConstraint("CK_ExternalOperations_Result", "([ResultReference] IS NULL AND [ResultUrl] IS NULL) OR ([ResultReference] IS NOT NULL AND [LeaseId] IS NULL AND (([Kind] = 1 AND [ResultUrl] IS NULL) OR ([Kind] = 2 AND [ResultUrl] IS NOT NULL)))");
        });
        operations.HasKey(operation => new { operation.BillingAccountId, operation.Kind });
        operations.Property(operation => operation.RequestData).HasMaxLength(16000).IsRequired();
        operations.Property(operation => operation.ResultReference).HasMaxLength(255);
        operations.Property(operation => operation.ResultUrl).HasMaxLength(2048);
        operations.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(operation => operation.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        var retired = modelBuilder.Entity<RetiredCheckoutRecord>();
        retired.ToTable("RetiredCheckouts", table => table.HasCheckConstraint("CK_RetiredCheckouts_OperationId_NotEmpty",
            "[OperationId] <> '00000000-0000-0000-0000-000000000000'"));
        retired.HasKey(operation => new { operation.BillingAccountId, operation.OperationId });
        retired.Property(operation => operation.RequestData).HasMaxLength(16000).IsRequired();
        retired.Property(operation => operation.SessionReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        retired.HasIndex(operation => new { operation.BillingAccountId, operation.SessionReference }).IsUnique();
        retired.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(operation => operation.BillingAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        var completions = modelBuilder.Entity<CheckoutCompletionRecord>();
        completions.ToTable("CheckoutCompletions", table =>
        {
            table.HasCheckConstraint("CK_CheckoutCompletions_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_CheckoutCompletions_PaymentStatus", "[PaymentStatus] IS NULL OR ([PaymentStatus] = N'paid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'paid')) OR ([PaymentStatus] = N'unpaid' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'unpaid')) OR ([PaymentStatus] = N'no_payment_required' AND DATALENGTH([PaymentStatus]) = DATALENGTH(N'no_payment_required'))");
        });
        completions.HasKey(item => item.SessionReference);
        completions.Property(item => item.SessionReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        completions.Property(item => item.CustomerReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        completions.Property(item => item.SubscriptionReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        completions.Property(item => item.RequestData).HasMaxLength(16000).IsRequired();
        completions.Property(item => item.PaymentStatus).HasMaxLength(32).UseCollation("Latin1_General_100_BIN2");
        completions.Property(item => item.LastEventReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        completions.HasIndex(item => item.SubscriptionReference).IsUnique();
        completions.HasIndex(item => new { item.BillingAccountId, item.OperationId }).IsUnique();
        completions.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(item => item.BillingAccountId).OnDelete(DeleteBehavior.Restrict);
        completions.HasOne<StripeWebhookRecord>().WithMany().HasForeignKey(item => item.LastEventReference).OnDelete(DeleteBehavior.Restrict);

        var changes = modelBuilder.Entity<SubscriptionChangeOperationRecord>();
        changes.ToTable("SubscriptionChangeOperations", table =>
        {
            table.HasCheckConstraint("CK_SubscriptionChangeOperations_OperationId_NotEmpty", "[OperationId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_SubscriptionChangeOperations_LeasePair", "([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL) OR ([LeaseId] IS NOT NULL AND [LeaseExpiresAt] IS NOT NULL)");
            table.HasCheckConstraint("CK_SubscriptionChangeOperations_Submission", "[SubmittedAt] IS NULL OR ([LeaseId] IS NULL AND [LeaseExpiresAt] IS NULL)");
            table.HasCheckConstraint("CK_SubscriptionChangeOperations_Observation", "([SubmittedAt] IS NOT NULL OR ([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL AND [ObservedLatestInvoiceReported] = 0 AND [ObservedLatestInvoiceReference] IS NULL)) AND (([ObservedHasPendingUpdate] IS NULL AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 0 AND [ObservedPendingUpdateExpiresAt] IS NULL) OR ([ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1 AND [ObservedPendingUpdateExpiresAt] IS NOT NULL)) AND ([ObservedLatestInvoiceReported] = 1 OR [ObservedLatestInvoiceReference] IS NULL)");
            table.HasCheckConstraint("CK_SubscriptionChangeOperations_PendingMarker", "[ObservedPendingMarkerMatches] IS NULL OR ([SubmittedAt] IS NOT NULL AND [ObservedHasPendingUpdate] IS NOT NULL AND [ObservedHasPendingUpdate] = 1)");
        });
        changes.HasKey(item => new { item.BillingAccountId, item.OperationId });
        changes.Property(item => item.SubscriptionReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2").IsRequired();
        changes.Property(item => item.RequestData).HasMaxLength(SubscriptionChangeJournalLimits.MaximumRequestLength).IsRequired();
        changes.Property(item => item.ObservedLatestInvoiceReference).HasMaxLength(255).UseCollation("Latin1_General_100_BIN2");
        changes.HasIndex(item => item.SubscriptionReference).IsUnique();
        changes.HasOne<BillingAccountRecord>().WithMany().HasForeignKey(item => item.BillingAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
