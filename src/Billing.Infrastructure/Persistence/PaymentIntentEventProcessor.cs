using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Serializes supported payment intent event reconciliation using a SQL transaction-owned application lock.</summary>
/// <remarks>This development-only processor records provider state, not a payment ledger or entitlement.</remarks>
public sealed class PaymentIntentEventProcessor : IPaymentIntentEventProcessor
{
    private static readonly string[] SupportedEventTypes =
    [
        "payment_intent.amount_capturable_updated", "payment_intent.canceled", "payment_intent.created",
        "payment_intent.partially_funded", "payment_intent.payment_failed", "payment_intent.processing",
        "payment_intent.requires_action", "payment_intent.succeeded"
    ];
    private readonly WebhookReconciliation reconciliation;
    private readonly IPaymentIntentStateSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a SQL-backed payment intent event processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current payment intent state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public PaymentIntentEventProcessor(IDbContextFactory<BillingDbContext> contexts, IPaymentIntentStateSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.PaymentIntentReconciliation",
            events => events.Where(item => SupportedEventTypes.Contains(EF.Functions.Collate(item.EventType, "Latin1_General_100_BIN2"))),
            ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var reference = WebhookReconciliation.ReadObjectReference(record, "payment_intent", "payment_intent.", PaymentIntentQueryService.IsValidCursor);
        var state = await WebhookReconciliation.RequestProviderAsync(token => provider.GetAsync(reference, token), cancellationToken);
        if (state is null || state.PaymentIntent is null || !string.Equals(state.PaymentIntent.Reference, reference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(state.CustomerReference) || state.CustomerReference.Length > 255 || state.CustomerReference != state.CustomerReference.Trim() ||
            string.IsNullOrWhiteSpace(state.PaymentIntent.Status) || state.PaymentIntent.Status.Length > 64 || state.PaymentIntent.Status != state.PaymentIntent.Status.Trim() ||
            string.IsNullOrWhiteSpace(state.PaymentIntent.Currency) || state.PaymentIntent.Currency.Length > 16 || state.PaymentIntent.Currency != state.PaymentIntent.Currency.Trim() ||
            state.PaymentIntent.Amount < 0 || state.PaymentIntent.AmountReceived < 0)
            throw new InvalidDataException("The provider returned invalid payment intent state.");
        var account = await WebhookReconciliation.FindAccountAsync(context, state.CustomerReference, cancellationToken);
        var snapshots = context.Set<PaymentIntentSnapshotRecord>();
        var snapshot = await snapshots.SingleOrDefaultAsync(item => item.Reference == reference, cancellationToken);
        if (snapshot is null)
        {
            snapshot = new PaymentIntentSnapshotRecord { Reference = reference, BillingAccountId = account.Id, CustomerReference = state.CustomerReference };
            snapshots.Add(snapshot);
        }
        else if (snapshot.BillingAccountId != account.Id || !string.Equals(snapshot.CustomerReference, state.CustomerReference, StringComparison.Ordinal))
            throw new InvalidDataException("The payment intent has a conflicting payer association.");
        snapshot.Status = state.PaymentIntent.Status;
        snapshot.Currency = state.PaymentIntent.Currency;
        snapshot.Amount = state.PaymentIntent.Amount;
        snapshot.AmountReceived = state.PaymentIntent.AmountReceived;
        snapshot.CreatedAt = state.PaymentIntent.CreatedAt;
        snapshot.RefreshedAt = clock.GetUtcNow();
        snapshot.LastEventReference = record.Reference;
    }
}
