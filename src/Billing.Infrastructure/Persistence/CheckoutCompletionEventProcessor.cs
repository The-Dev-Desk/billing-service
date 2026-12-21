using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Associates completed Checkout sessions with their journaled proposal and provider subscription.</summary>
/// <remarks>The association does not establish payment, current subscription quantities, or entitlements.</remarks>
public sealed class CheckoutCompletionEventProcessor : ICheckoutCompletionEventProcessor
{
    private static readonly string[] SupportedEventTypes =
    [
        "checkout.session.completed", "checkout.session.async_payment_succeeded", "checkout.session.async_payment_failed"
    ];
    private readonly WebhookReconciliation reconciliation;
    private readonly ICheckoutStatusSource provider;
    private readonly TimeProvider clock;

    /// <summary>Creates a Checkout completion processor.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="provider">The current Checkout session state source.</param>
    /// <param name="clock">The clock used for retry scheduling.</param>
    public CheckoutCompletionEventProcessor(IDbContextFactory<BillingDbContext> contexts, ICheckoutStatusSource provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        reconciliation = new WebhookReconciliation(contexts, clock);
    }

    /// <inheritdoc />
    public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
        reconciliation.ProcessNextAsync("Billing.CheckoutCompletionReconciliation",
            events => events.Where(item => SupportedEventTypes.Contains(EF.Functions.Collate(item.EventType, "Latin1_General_100_BIN2"))),
            ReconcileAsync, cancellationToken);

    private async Task ReconcileAsync(BillingDbContext context, StripeWebhookRecord record, CancellationToken cancellationToken)
    {
        var reference = WebhookReconciliation.ReadObjectReference(record, "checkout.session", "checkout.session.",
            value => value is not null && ProviderCursor.IsValid(value, "cs_test_"));
        var (operation, account) = await WebhookReconciliation.FindCheckoutAsync(context, reference, cancellationToken);
        _ = CheckoutProposalReader.Parse(account.Id, operation.OperationId, operation.RequestData, true);
        CheckoutSessionStatus state;
        try
        {
            state = await WebhookReconciliation.RequestProviderAsync(
                token => provider.GetAsync(reference, account.CustomerReference!, token), cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // Provider exception messages can contain sensitive response data.
            throw new InvalidOperationException("The Checkout provider encountered an unexpected failure.");
        }
        if (state is null || !string.Equals(state.Reference, reference, StringComparison.Ordinal) || state.Status != "complete" ||
            state.PaymentStatus is not ("paid" or "unpaid" or "no_payment_required") || state.SubscriptionReference is null ||
            !SubscriptionQueryService.IsValidCursor(state.SubscriptionReference))
            throw new InvalidDataException("The provider returned an incomplete or mismatched Checkout session.");
        var records = context.Set<CheckoutCompletionRecord>();
        var existing = await records.SingleOrDefaultAsync(item => item.SessionReference == reference, cancellationToken);
        if (existing is null)
        {
            if (await records.AnyAsync(item => item.SubscriptionReference == state.SubscriptionReference ||
                (item.BillingAccountId == account.Id && item.OperationId == operation.OperationId), cancellationToken))
                throw new InvalidDataException("The subscription or operation has a conflicting Checkout association.");
            existing = new CheckoutCompletionRecord
            {
                SessionReference = reference, BillingAccountId = account.Id, CustomerReference = account.CustomerReference!,
                SubscriptionReference = state.SubscriptionReference, OperationId = operation.OperationId, RequestData = operation.RequestData
            };
            records.Add(existing);
        }
        else if (existing.BillingAccountId != account.Id || existing.OperationId != operation.OperationId ||
            !string.Equals(existing.CustomerReference, account.CustomerReference, StringComparison.Ordinal) ||
            !string.Equals(existing.SubscriptionReference, state.SubscriptionReference, StringComparison.Ordinal) ||
            !string.Equals(existing.RequestData, operation.RequestData, StringComparison.Ordinal))
            throw new InvalidDataException("The Checkout session has a conflicting recorded association.");
        existing.PaymentStatus = state.PaymentStatus;
        existing.RefreshedAt = clock.GetUtcNow();
        existing.LastEventReference = record.Reference;
    }
}
