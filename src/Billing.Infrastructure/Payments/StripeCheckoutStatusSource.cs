using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves the current test-mode state of a recorded Stripe Checkout session.</summary>
public sealed class StripeCheckoutStatusSource : ICheckoutStatusSource
{
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);
    private readonly IStripeClient client;

    /// <summary>Creates a status source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeCheckoutStatusSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
    {
        if (reference is null || !ProviderCursor.IsValid(reference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(reference));
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        var session = await new Stripe.Checkout.SessionService(client).GetAsync(reference, cancellationToken: timeout.Token);
        bool liveMode;
        try
        {
            liveMode = StripeResponseFields.RequiredBoolean(session, "livemode");
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned a Checkout session without valid mode information.", exception);
        }
        if (!string.Equals(session.Id, reference, StringComparison.Ordinal) ||
            !string.Equals(session.CustomerId, customerReference, StringComparison.Ordinal) ||
            session.Mode != "subscription" || liveMode ||
            session.Status is not ("open" or "complete" or "expired") ||
            session.PaymentStatus is not ("paid" or "unpaid" or "no_payment_required") ||
            !SubscriptionQueryService.IsValidCursor(session.SubscriptionId))
            throw new InvalidDataException("Stripe returned an invalid or mismatched Checkout session.");
        return new CheckoutSessionStatus(session.Id, session.Status, session.PaymentStatus, session.SubscriptionId);
    }
}
