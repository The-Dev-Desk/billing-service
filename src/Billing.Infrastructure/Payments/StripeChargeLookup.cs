using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves a test-mode charge and verifies its customer and payment intent association.</summary>
internal static class StripeChargeLookup
{
    /// <summary>Retrieves a charge and verifies that it matches the supplied provider references.</summary>
    /// <param name="client">The configured Stripe client.</param>
    /// <param name="chargeReference">The expected charge identifier.</param>
    /// <param name="paymentIntentReference">The associated payment intent, if supplied by the related object.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The verified test-mode charge.</returns>
    /// <exception cref="InvalidDataException">The charge or its association is invalid.</exception>
    internal static async Task<Charge> GetAsync(IStripeClient client, string chargeReference, string? paymentIntentReference, CancellationToken cancellationToken)
    {
        var charge = await new ChargeService(client).GetAsync(chargeReference, cancellationToken: cancellationToken);
        if (!string.Equals(charge.Id, chargeReference, StringComparison.Ordinal) ||
            StripeResponseFields.RequiredBoolean(charge, "livemode") || string.IsNullOrWhiteSpace(charge.CustomerId) ||
            !ProviderCursor.IsValid(charge.PaymentIntentId, "pi_") ||
            (paymentIntentReference is not null && !string.Equals(paymentIntentReference, charge.PaymentIntentId, StringComparison.Ordinal)))
            throw new InvalidDataException("Stripe returned a charge with an invalid customer or payment intent association.");
        return charge;
    }
}
