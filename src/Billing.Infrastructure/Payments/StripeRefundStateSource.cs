using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves a Stripe refund and verifies its test-mode charge and customer.</summary>
public sealed class StripeRefundStateSource : IRefundStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a refund state source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeRefundStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<ProviderRefundState> GetAsync(string reference, CancellationToken cancellationToken)
    {
        if (reference is null || !ProviderCursor.IsValid(reference, "re_"))
            throw new ArgumentException("A valid refund reference is required.", nameof(reference));
        var refund = await new RefundService(client).GetAsync(reference, cancellationToken: cancellationToken);
        if (!string.Equals(refund.Id, reference, StringComparison.Ordinal) || refund.ChargeId is null ||
            !ProviderCursor.IsValid(refund.ChargeId, "ch_") ||
            refund.Status is not ("pending" or "requires_action" or "succeeded" or "failed" or "canceled") ||
            string.IsNullOrWhiteSpace(refund.Currency) || refund.Currency.Length > 16 || refund.Currency != refund.Currency.Trim() ||
            refund.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
            !ProviderCursor.IsValid(refund.PaymentIntentId, "pi_"))
            throw new InvalidDataException("Stripe returned a refund without supported charge and status information.");

        try
        {
            var amount = StripeResponseFields.RequiredNonnegativeInteger(raw, "amount");
            var created = StripeResponseFields.RequiredTimestamp(raw, "created");
            var charge = await StripeChargeLookup.GetAsync(client, refund.ChargeId, refund.PaymentIntentId, cancellationToken);
            if (!string.Equals(charge.Currency, refund.Currency, StringComparison.Ordinal) ||
                (refund.CustomerId is not null && !string.Equals(refund.CustomerId, charge.CustomerId, StringComparison.Ordinal)))
                throw new InvalidDataException("Stripe returned a refund with an invalid charge or customer association.");
            return new ProviderRefundState(reference, charge.CustomerId, charge.Id, charge.PaymentIntentId,
                refund.Status, refund.Currency, amount, created);
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned an incomplete refund or charge.", exception);
        }
    }
}
