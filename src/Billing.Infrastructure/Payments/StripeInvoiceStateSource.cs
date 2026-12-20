using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Retrieves current test-mode invoice state from Stripe.</summary>
public sealed class StripeInvoiceStateSource : IInvoiceStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a state source for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeInvoiceStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<ProviderInvoiceState> GetAsync(string reference, CancellationToken cancellationToken)
    {
        if (reference is null || !InvoiceQueryService.IsValidCursor(reference))
            throw new ArgumentException("A valid invoice reference is required.", nameof(reference));
        var invoice = await new InvoiceService(client).GetAsync(reference, cancellationToken: cancellationToken);
        try
        {
            if (!string.Equals(invoice.Id, reference, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(invoice.CustomerId) ||
                StripeResponseFields.RequiredBoolean(invoice, "livemode"))
                throw new InvalidDataException("Stripe returned an invalid or live-mode invoice.");
            return new ProviderInvoiceState(invoice.CustomerId, StripeInvoiceReader.Map(invoice));
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("Stripe returned an incomplete invoice.", exception);
        }
    }
}
