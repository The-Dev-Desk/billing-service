using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Verifies Stripe webhook signatures and the configured mode.</summary>
/// <remarks>Verified events still require durable deduplication and reconciliation before changing entitlements.</remarks>
public sealed class StripeWebhookVerifier : IWebhookVerifier
{
    private readonly string signingSecret;
    private readonly bool liveMode;

    /// <summary>Creates a verifier for one Stripe webhook endpoint secret and environment.</summary>
    /// <param name="signingSecret">The endpoint signing secret from a secure configuration source.</param>
    /// <param name="liveMode">Whether the configured Stripe account is in live mode.</param>
    /// <exception cref="ArgumentException">The signing secret is missing.</exception>
    public StripeWebhookVerifier(string signingSecret, bool liveMode)
    {
        if (string.IsNullOrWhiteSpace(signingSecret))
            throw new ArgumentException("A webhook signing secret is required.", nameof(signingSecret));
        this.signingSecret = signingSecret;
        this.liveMode = liveMode;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The payload or signature is missing.</exception>
    /// <exception cref="StripeException">The signature, timestamp, payload, or API version is invalid.</exception>
    /// <exception cref="InvalidOperationException">The event is for the wrong mode or lacks an identifier or type.</exception>
    public VerifiedProviderEvent Verify(string payload, string signature)
    {
        if (string.IsNullOrEmpty(payload))
            throw new ArgumentException("A webhook payload is required.", nameof(payload));
        if (string.IsNullOrWhiteSpace(signature))
            throw new ArgumentException("A webhook signature is required.", nameof(signature));

        var stripeEvent = EventUtility.ConstructEvent(payload, signature, signingSecret);
        if (stripeEvent.Livemode != liveMode)
            throw new InvalidOperationException("The Stripe event mode does not match the configured mode.");
        if (string.IsNullOrWhiteSpace(stripeEvent.Id) || string.IsNullOrWhiteSpace(stripeEvent.Type))
            throw new InvalidOperationException("The Stripe event is missing its identifier or type.");

        return new VerifiedProviderEvent(stripeEvent.Id, stripeEvent.Type,
            new DateTimeOffset(stripeEvent.Created.ToUniversalTime()), payload);
    }
}
