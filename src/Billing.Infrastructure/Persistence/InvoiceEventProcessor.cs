using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Serializes supported invoice event reconciliation using a SQL transaction-owned application lock.</summary>
/// <remarks>This development-only processor records provider invoice state and does not grant entitlements.</remarks>
public sealed class InvoiceEventProcessor : IInvoiceEventProcessor
{
    private static readonly string[] SupportedEventTypes =
    [
        "invoice.created", "invoice.updated", "invoice.finalized", "invoice.finalization_failed", "invoice.paid",
        "invoice.payment_succeeded", "invoice.payment_failed", "invoice.payment_action_required", "invoice.voided",
        "invoice.marked_uncollectible"
    ];
    private readonly WebhookReconciliation reconciliation;
    private readonly IInvoiceStateSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed invoice event processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current invoice state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public InvoiceEventProcessor(IDbContextFactory<BillingDbContext> contexts, IInvoiceStateSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.InvoiceReconciliation",
            events => events.Where(item => SupportedEventTypes.Contains(EF.Functions.Collate(item.EventType, "Latin1_General_100_BIN2"))),
            ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var reference = WebhookReconciliation.ReadObjectReference(record, "invoice", "invoice.", InvoiceQueryService.IsValidCursor);
        var state = await WebhookReconciliation.RequestProviderAsync(token => provider.GetAsync(reference, token), cancellationToken);
        if (state is null || state.Invoice is null || !string.Equals(state.Invoice.Reference, reference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(state.CustomerReference) || state.CustomerReference.Length > 255 || state.CustomerReference != state.CustomerReference.Trim() ||
            string.IsNullOrWhiteSpace(state.Invoice.Status) || state.Invoice.Status.Length > 64 || state.Invoice.Status != state.Invoice.Status.Trim() ||
            string.IsNullOrWhiteSpace(state.Invoice.Currency) || state.Invoice.Currency.Length > 16 || state.Invoice.Currency != state.Invoice.Currency.Trim() ||
            state.Invoice.AmountDue < 0 || state.Invoice.AmountPaid < 0 ||
            !SubscriptionQueryService.IsValidCursor(state.Invoice.SubscriptionReference))
            throw new InvalidDataException("The provider returned invalid invoice state.");
        var account = await WebhookReconciliation.FindAccountAsync(context, state.CustomerReference, cancellationToken);
        var snapshots = context.Set<InvoiceSnapshotRecord>();
        var snapshot = await snapshots.SingleOrDefaultAsync(item => item.Reference == reference, cancellationToken);
        if (snapshot is null)
        {
            snapshot = new InvoiceSnapshotRecord { Reference = reference, BillingAccountId = account.Id, CustomerReference = state.CustomerReference };
            snapshots.Add(snapshot);
        }
        else if (snapshot.BillingAccountId != account.Id || !string.Equals(snapshot.CustomerReference, state.CustomerReference, StringComparison.Ordinal) ||
            (snapshot.SubscriptionReference is not null && !string.Equals(snapshot.SubscriptionReference, state.Invoice.SubscriptionReference, StringComparison.Ordinal)))
            throw new InvalidDataException("The invoice has a conflicting payer or subscription association.");
        snapshot.SubscriptionReference = state.Invoice.SubscriptionReference;
        snapshot.Status = state.Invoice.Status;
        snapshot.Currency = state.Invoice.Currency;
        snapshot.AmountDue = state.Invoice.AmountDue;
        snapshot.AmountPaid = state.Invoice.AmountPaid;
        snapshot.CreatedAt = state.Invoice.CreatedAt;
        snapshot.RefreshedAt = clock.GetUtcNow();
        snapshot.LastEventReference = record.Reference;
    }
}
