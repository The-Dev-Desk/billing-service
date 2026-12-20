using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves a Stripe dispute and verifies its test-mode charge and customer.</summary>
public sealed class StripeDisputeStateSource : IDisputeStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a dispute state source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeDisputeStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken)
    {
        if (reference is null || !ProviderCursor.IsValid(reference, "du_"))
            throw new ArgumentException("A valid dispute reference is required.", nameof(reference));
        var dispute = await new DisputeService(client).GetAsync(reference, cancellationToken: cancellationToken);
        if (!string.Equals(dispute.Id, reference, StringComparison.Ordinal) || dispute.ChargeId is null ||
            !ProviderCursor.IsValid(dispute.ChargeId, "ch_") || !ProviderCursor.IsValid(dispute.PaymentIntentId, "pi_") ||
            string.IsNullOrWhiteSpace(dispute.Status) || dispute.Status.Length > 64 || dispute.Status != dispute.Status.Trim() ||
            string.IsNullOrWhiteSpace(dispute.Currency) || dispute.Currency.Length > 16 || dispute.Currency != dispute.Currency.Trim() ||
            dispute.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
            !raw.TryGetProperty("evidence_details", out var details) || details.ValueKind != JsonValueKind.Object ||
            !details.TryGetProperty("due_by", out var due))
            throw new InvalidDataException("Stripe returned a dispute without required charge or deadline information.");

        try
        {
            if (StripeResponseFields.RequiredBoolean(dispute, "livemode"))
                throw new InvalidDataException("Stripe returned a live-mode dispute.");
            var amount = StripeResponseFields.RequiredNonnegativeInteger(raw, "amount");
            var created = StripeResponseFields.RequiredTimestamp(raw, "created");
            long? deadline = due.ValueKind == JsonValueKind.Null ? null : StripeResponseFields.RequiredNonnegativeInteger(details, "due_by");
            if (deadline > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                throw new InvalidDataException("Stripe returned an invalid dispute deadline.");
            var charge = await StripeChargeLookup.GetAsync(client, dispute.ChargeId, dispute.PaymentIntentId, cancellationToken);
            return new ProviderDisputeState(reference, charge.CustomerId, charge.Id, charge.PaymentIntentId,
                dispute.Status, dispute.Currency, amount, created, deadline);
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned an incomplete dispute or charge.", exception);
        }
    }
}
