using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Serializes supported refund event reconciliation using a SQL transaction-owned application lock.</summary>
/// <remarks>This development-only processor records provider state, not a payment ledger or entitlement.</remarks>
public sealed class RefundEventProcessor : IRefundEventProcessor
{
    private static readonly string[] SupportedEventTypes =
    [
        "refund.created", "refund.updated", "refund.failed", "charge.refund.updated"
    ];
    private readonly WebhookReconciliation reconciliation;
    private readonly IRefundStateSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed refund event processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current refund state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public RefundEventProcessor(IDbContextFactory<BillingDbContext> contexts, IRefundStateSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.RefundReconciliation",
            events => events.Where(item => SupportedEventTypes.Contains(EF.Functions.Collate(item.EventType, "Latin1_General_100_BIN2"))),
            ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var prefix = record.EventType == "charge.refund.updated" ? "charge.refund." : "refund.";
        var reference = WebhookReconciliation.ReadObjectReference(record, "refund", prefix, value => ProviderCursor.IsValid(value, "re_"));
        var state = await WebhookReconciliation.RequestProviderAsync(token => provider.GetAsync(reference, token), cancellationToken);
        if (state is null || !string.Equals(state.Reference, reference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(state.CustomerReference) || state.CustomerReference.Length > 255 || state.CustomerReference != state.CustomerReference.Trim() ||
            state.ChargeReference is null || !ProviderCursor.IsValid(state.ChargeReference, "ch_") ||
            !ProviderCursor.IsValid(state.PaymentIntentReference, "pi_") ||
            state.Status is not ("pending" or "requires_action" or "succeeded" or "failed" or "canceled") ||
            string.IsNullOrWhiteSpace(state.Currency) || state.Currency.Length > 16 || state.Currency != state.Currency.Trim() || state.Amount < 0)
            throw new InvalidDataException("The provider returned invalid refund state.");
        var account = await WebhookReconciliation.FindAccountAsync(context, state.CustomerReference, cancellationToken);
        var snapshots = context.Set<RefundSnapshotRecord>();
        var snapshot = await snapshots.SingleOrDefaultAsync(item => item.Reference == reference, cancellationToken);
        if (snapshot is null)
        {
            snapshot = new RefundSnapshotRecord
            {
                Reference = reference, BillingAccountId = account.Id, CustomerReference = state.CustomerReference,
                ChargeReference = state.ChargeReference
            };
            snapshots.Add(snapshot);
        }
        else if (snapshot.BillingAccountId != account.Id || !string.Equals(snapshot.CustomerReference, state.CustomerReference, StringComparison.Ordinal) ||
            !string.Equals(snapshot.ChargeReference, state.ChargeReference, StringComparison.Ordinal) ||
            (snapshot.PaymentIntentReference is not null && !string.Equals(snapshot.PaymentIntentReference, state.PaymentIntentReference, StringComparison.Ordinal)))
            throw new InvalidDataException("The refund has a conflicting payer or charge association.");
        snapshot.PaymentIntentReference = state.PaymentIntentReference;
        snapshot.Status = state.Status;
        snapshot.Currency = state.Currency;
        snapshot.Amount = state.Amount;
        snapshot.CreatedAt = state.CreatedAt;
        snapshot.RefreshedAt = clock.GetUtcNow();
        snapshot.LastEventReference = record.Reference;
    }
}
