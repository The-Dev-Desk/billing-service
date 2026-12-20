using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves current test-mode subscription state from Stripe.</summary>
public sealed class StripeSubscriptionStateSource : ISubscriptionStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a state source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeSubscriptionStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<ProviderSubscriptionState> GetAsync(string reference, CancellationToken cancellationToken)
    {
        if (reference is null || !SubscriptionQueryService.IsValidCursor(reference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(reference));
        var subscription = await new SubscriptionService(client).GetAsync(reference, cancellationToken: cancellationToken);
        try
        {
            if (!string.Equals(subscription.Id, reference, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(subscription.CustomerId) ||
                string.IsNullOrWhiteSpace(subscription.Status) || StripeResponseFields.RequiredBoolean(subscription, "livemode"))
                throw new InvalidDataException("Stripe returned an invalid or live-mode subscription.");
            var (pending, expiresAt) = StripePendingSubscriptionUpdate.Read(subscription);
            return new ProviderSubscriptionState(subscription.Id, subscription.CustomerId, subscription.Status,
                StripeResponseFields.RequiredBoolean(subscription, "cancel_at_period_end"), subscription.CancelAt, subscription.CanceledAt, subscription.TrialEnd,
                pending, expiresAt);
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned an incomplete subscription.", exception);
        }
    }
}
