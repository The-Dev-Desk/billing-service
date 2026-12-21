using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Validates that an expired test-mode Stripe Checkout session cannot be completed or recovered.</summary>
public sealed class StripeCheckoutReplacementValidator : ICheckoutReplacementValidator
{
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);
    private readonly IStripeClient client;

    /// <summary>Creates a validator for the configured Stripe account.</summary>
    /// <param name="client">The configured Stripe client.</param>
    public StripeCheckoutReplacementValidator(IStripeClient client) => this.client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc />
    public async Task EnsureReplaceableAsync(string reference, string customerReference, CancellationToken cancellationToken)
    {
        if (reference is null || !ProviderCursor.IsValid(reference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(reference));
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        var session = await new Stripe.Checkout.SessionService(client).GetAsync(reference, cancellationToken: timeout.Token);
        if (!string.Equals(session.Id, reference, StringComparison.Ordinal) ||
            !string.Equals(session.CustomerId, customerReference, StringComparison.Ordinal) || session.Mode != "subscription" ||
            StripeResponseFields.RequiredBoolean(session, "livemode") ||
            session.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
            !raw.TryGetProperty("subscription", out var subscription) ||
            !raw.TryGetProperty("after_expiration", out var afterExpiration))
            throw new InvalidOperationException("Stripe returned an incomplete or mismatched Checkout session.");
        if (session.Status != "expired" || session.PaymentStatus != "unpaid" || subscription.ValueKind != JsonValueKind.Null ||
            !RecoveryDisabled(afterExpiration))
            throw new PaymentOperationException(ExternalOperationClaimStatus.Conflict);
    }

    private static bool RecoveryDisabled(JsonElement afterExpiration)
    {
        if (afterExpiration.ValueKind == JsonValueKind.Null)
            return true;
        if (afterExpiration.ValueKind != JsonValueKind.Object || !afterExpiration.TryGetProperty("recovery", out var recovery))
            return false;
        if (recovery.ValueKind == JsonValueKind.Null)
            return true;
        return recovery.ValueKind == JsonValueKind.Object && recovery.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False &&
            (!recovery.TryGetProperty("url", out var url) || url.ValueKind == JsonValueKind.Null);
    }
}
