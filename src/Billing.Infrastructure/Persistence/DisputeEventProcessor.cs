using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Serializes supported dispute event reconciliation using a SQL transaction-owned application lock.</summary>
/// <remarks>This development-only processor records provider state, not a payment ledger or entitlement.</remarks>
public sealed class DisputeEventProcessor : IDisputeEventProcessor
{
    private static readonly string[] SupportedEventTypes =
    [
        "charge.dispute.created", "charge.dispute.updated", "charge.dispute.closed",
        "charge.dispute.funds_withdrawn", "charge.dispute.funds_reinstated"
    ];
    private readonly WebhookReconciliation reconciliation;
    private readonly IDisputeStateSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed dispute event processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current dispute state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public DisputeEventProcessor(IDbContextFactory<BillingDbContext> contexts, IDisputeStateSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.DisputeReconciliation",
            events => events.Where(item => SupportedEventTypes.Contains(EF.Functions.Collate(item.EventType, "Latin1_General_100_BIN2"))),
            ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var reference = WebhookReconciliation.ReadObjectReference(record, "dispute", "charge.dispute.", value => ProviderCursor.IsValid(value, "du_"));
        var state = await WebhookReconciliation.RequestProviderAsync(token => provider.GetAsync(reference, token), cancellationToken);
        if (state is null || !string.Equals(state.Reference, reference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(state.CustomerReference) || state.CustomerReference.Length > 255 || state.CustomerReference != state.CustomerReference.Trim() ||
            state.ChargeReference is null || !ProviderCursor.IsValid(state.ChargeReference, "ch_") ||
            !ProviderCursor.IsValid(state.PaymentIntentReference, "pi_") ||
            string.IsNullOrWhiteSpace(state.Status) || state.Status.Length > 64 || state.Status != state.Status.Trim() ||
            string.IsNullOrWhiteSpace(state.Currency) || state.Currency.Length > 16 || state.Currency != state.Currency.Trim() || state.Amount < 0 ||
            state.EvidenceDueUnixSeconds < 0 || state.EvidenceDueUnixSeconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            throw new InvalidDataException("The provider returned invalid dispute state.");
        var account = await WebhookReconciliation.FindAccountAsync(context, state.CustomerReference, cancellationToken);
        var snapshots = context.Set<DisputeSnapshotRecord>();
        var snapshot = await snapshots.SingleOrDefaultAsync(item => item.Reference == reference, cancellationToken);
        if (snapshot is null)
        {
            snapshot = new DisputeSnapshotRecord
            {
                Reference = reference, BillingAccountId = account.Id, CustomerReference = state.CustomerReference,
                ChargeReference = state.ChargeReference
            };
            snapshots.Add(snapshot);
        }
        else if (snapshot.BillingAccountId != account.Id || !string.Equals(snapshot.CustomerReference, state.CustomerReference, StringComparison.Ordinal) ||
            !string.Equals(snapshot.ChargeReference, state.ChargeReference, StringComparison.Ordinal) ||
            (snapshot.PaymentIntentReference is not null && !string.Equals(snapshot.PaymentIntentReference, state.PaymentIntentReference, StringComparison.Ordinal)))
            throw new InvalidDataException("The dispute has a conflicting payer or charge association.");
        snapshot.PaymentIntentReference = state.PaymentIntentReference;
        snapshot.Status = state.Status;
        snapshot.Currency = state.Currency;
        snapshot.Amount = state.Amount;
        snapshot.CreatedAt = state.CreatedAt;
        snapshot.EvidenceDueUnixSeconds = state.EvidenceDueUnixSeconds;
        snapshot.RefreshedAt = clock.GetUtcNow();
        snapshot.LastEventReference = record.Reference;
    }
}
