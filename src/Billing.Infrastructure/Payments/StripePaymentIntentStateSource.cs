using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves current test-mode payment intent state from Stripe.</summary>
public sealed class StripePaymentIntentStateSource : IPaymentIntentStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a state source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripePaymentIntentStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<ProviderPaymentIntentState> GetAsync(string reference, CancellationToken cancellationToken)
    {
        if (reference is null || !PaymentIntentQueryService.IsValidCursor(reference))
            throw new ArgumentException("A valid payment intent reference is required.", nameof(reference));
        var intent = await new PaymentIntentService(client).GetAsync(reference, cancellationToken: cancellationToken);
        try
        {
            if (!string.Equals(intent.Id, reference, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(intent.CustomerId))
                throw new InvalidDataException("Stripe returned a payment intent with an invalid customer or identifier.");
            return new ProviderPaymentIntentState(intent.CustomerId, StripePaymentIntentReader.Map(intent));
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned an invalid payment intent.", exception);
        }
    }
}
