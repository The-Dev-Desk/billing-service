using System.Net;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads a correlated test-mode invoice without interpreting it as an entitlement.</summary>
public sealed class StripeSubscriptionChangeInvoiceSource : ISubscriptionChangeInvoiceSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a test-mode invoice source.</summary>
    /// <param name="client">The configured Stripe client.</param>
    public StripeSubscriptionChangeInvoiceSource(IStripeClient client)
    {
        StripeOperationHelpers.RequireTestClient(client);
        this.client = client;
    }

    /// <inheritdoc />
    public async Task<SubscriptionChangeInvoice> GetAsync(string customerReference, string subscriptionReference, string invoiceReference,
        CancellationToken cancellationToken)
    {
        if (customerReference is null || !ProviderCursor.IsValid(customerReference, "cus_") ||
            subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference) ||
            invoiceReference is null || !InvoiceQueryService.IsValidCursor(invoiceReference))
            throw new ArgumentException("Valid customer, subscription, and invoice references are required.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        Invoice invoice;
        try
        {
            invoice = await new InvoiceService(client).GetAsync(invoiceReference, cancellationToken: timeout.Token);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && exception.StripeError?.Code == "resource_missing")
        {
            throw new InvoiceAccessException();
        }
        if (!string.Equals(invoice.Id, invoiceReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned a different invoice than requested.");
        if (!string.Equals(invoice.CustomerId, customerReference, StringComparison.Ordinal))
            throw new InvoiceAccessException();
        var view = StripeInvoiceReader.Map(invoice);
        if (!string.Equals(view.SubscriptionReference, subscriptionReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned an invoice without the expected subscription association.");
        return new SubscriptionChangeInvoice(view.Status, view.Status == "open" ? view.HostedUrl : null);
    }
}
