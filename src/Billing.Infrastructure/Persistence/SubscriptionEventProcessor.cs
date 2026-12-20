using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Serializes subscription event reconciliation using a SQL transaction-owned application lock.</summary>
/// <remarks>This development-only processor records provider state, not payment confirmation or entitlements.</remarks>
public sealed class SubscriptionEventProcessor : ISubscriptionEventProcessor
{
    private readonly WebhookReconciliation reconciliation;
    private readonly ISubscriptionStateSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed subscription event processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current subscription state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public SubscriptionEventProcessor(IDbContextFactory<BillingDbContext> contexts, ISubscriptionStateSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.SubscriptionReconciliation",
            events => events.Where(item => item.EventType.StartsWith("customer.subscription.")), ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var reference = WebhookReconciliation.ReadObjectReference(record, "subscription", "customer.subscription.", SubscriptionQueryService.IsValidCursor);
        var state = await WebhookReconciliation.RequestProviderAsync(token => provider.GetAsync(reference, token), cancellationToken);
        await ApplyStateAsync(context, record, reference, state, cancellationToken);
    }

    private async Task ApplyStateAsync(BillingDbContext context, StripeWebhookRecord record, string expectedReference,
        ProviderSubscriptionState state, CancellationToken cancellationToken)
    {
        if (state is null || !string.Equals(state.Reference, expectedReference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(state.CustomerReference) || state.CustomerReference.Length > 255 || state.CustomerReference != state.CustomerReference.Trim() ||
            string.IsNullOrWhiteSpace(state.Status) || state.Status.Length > 64 || state.Status != state.Status.Trim() ||
            (state.HasPendingUpdate == true) != state.PendingUpdateExpiresAt.HasValue)
            throw new InvalidDataException("The provider returned invalid subscription state.");
        var account = await WebhookReconciliation.FindAccountAsync(context, state.CustomerReference, cancellationToken);
        var snapshots = context.Set<SubscriptionSnapshotRecord>();
        var snapshot = await snapshots.SingleOrDefaultAsync(item => item.Reference == expectedReference, cancellationToken);
        if (snapshot is null)
        {
            snapshot = new SubscriptionSnapshotRecord { Reference = expectedReference, BillingAccountId = account.Id, CustomerReference = state.CustomerReference };
            snapshots.Add(snapshot);
        }
        else if (snapshot.BillingAccountId != account.Id || !string.Equals(snapshot.CustomerReference, state.CustomerReference, StringComparison.Ordinal))
            throw new InvalidDataException("The subscription has a conflicting payer association.");
        snapshot.Status = state.Status;
        snapshot.CancelAtPeriodEnd = state.CancelAtPeriodEnd;
        snapshot.CancelAt = state.CancelAt;
        snapshot.CanceledAt = state.CanceledAt;
        snapshot.TrialEnd = state.TrialEnd;
        snapshot.HasPendingUpdate = state.HasPendingUpdate;
        snapshot.PendingUpdateExpiresAt = state.PendingUpdateExpiresAt;
        snapshot.RefreshedAt = clock.GetUtcNow();
        snapshot.LastEventReference = record.Reference;
    }

}
