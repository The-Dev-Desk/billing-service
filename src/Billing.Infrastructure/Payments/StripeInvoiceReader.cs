using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads bounded invoice pages from Stripe.</summary>
public sealed class StripeInvoiceReader : IInvoiceReader
{
    private const int PageSize = 25;
    private readonly IStripeClient client;

    /// <summary>Creates a reader using the configured Stripe account.</summary>
    /// <param name="client">The Stripe client for the intended account and environment.</param>
    public StripeInvoiceReader(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<InvoicePage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (!InvoiceQueryService.IsValidCursor(startingAfter))
            throw new ArgumentException("The invoice cursor is invalid.", nameof(startingAfter));
        var page = await new InvoiceService(client).ListAsync(new InvoiceListOptions
        {
            Customer = customerReference,
            Limit = PageSize,
            StartingAfter = startingAfter
        }, cancellationToken: cancellationToken);
        if (page.Data is null || page.Data.Any(invoice => !string.Equals(invoice.CustomerId, customerReference, StringComparison.Ordinal)))
            throw new InvalidOperationException("Stripe returned an invoice page with an unexpected customer.");
        var invoices = page.Data.Select(Map).ToArray();
        var hasMore = StripeResponseFields.RequiredResponseBoolean(page, "has_more");
        if (hasMore && invoices.Length == 0)
            throw new InvalidOperationException("Stripe returned an incomplete invoice page without a cursor.");
        return new InvoicePage(invoices, hasMore ? invoices[^1].Reference : null);
    }

    /// <summary>Validates and maps a provider invoice without deriving entitlements.</summary>
    /// <param name="invoice">The Stripe invoice.</param>
    /// <returns>The validated invoice view.</returns>
    internal static InvoiceView Map(Invoice invoice)
    {
        if (invoice.Id is null || !InvoiceQueryService.IsValidCursor(invoice.Id) || string.IsNullOrWhiteSpace(invoice.Status) ||
            string.IsNullOrWhiteSpace(invoice.Currency) || invoice.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw)
            throw new InvalidOperationException("Stripe returned an incomplete invoice.");
        if (StripeResponseFields.RequiredBoolean(invoice, "livemode"))
            throw new InvalidOperationException("Stripe returned a live-mode invoice.");
        var due = StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_due");
        var paid = StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_paid");
        var created = StripeResponseFields.RequiredTimestamp(raw, "created");
        Uri? hostedUrl = null;
        if (invoice.HostedInvoiceUrl is not null &&
            (!Uri.TryCreate(invoice.HostedInvoiceUrl, UriKind.Absolute, out hostedUrl) || hostedUrl.Scheme != Uri.UriSchemeHttps ||
             !string.IsNullOrEmpty(hostedUrl.UserInfo)))
            throw new InvalidOperationException("Stripe returned an invalid hosted invoice URL.");
        return new InvoiceView(invoice.Id, invoice.Number, invoice.Status, invoice.Currency, due, paid, created, hostedUrl,
            ReadSubscriptionReference(raw));
    }

    /// <summary>Reads the provider-reported subscription parent when present.</summary>
    /// <param name="raw">The raw invoice response.</param>
    /// <returns>The subscription identifier, or null when no subscription parent is supplied.</returns>
    internal static string? ReadSubscriptionReference(JsonElement raw)
    {
        if (!raw.TryGetProperty("parent", out var parent) || parent.ValueKind == JsonValueKind.Null)
            return null;
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Stripe returned an invalid invoice parent.");
        if (type.GetString() == "quote_details")
        {
            if (!parent.TryGetProperty("quote_details", out var quote) || quote.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Stripe returned incomplete invoice quote details.");
            return null;
        }
        if (type.GetString() != "subscription_details" || !parent.TryGetProperty("subscription_details", out var details) ||
            details.ValueKind != JsonValueKind.Object || !details.TryGetProperty("subscription", out var subscription))
            throw new InvalidOperationException("Stripe returned incomplete invoice subscription details.");
        if (subscription.ValueKind == JsonValueKind.Object)
        {
            if (!subscription.TryGetProperty("id", out subscription))
                throw new InvalidOperationException("Stripe returned an invalid invoice subscription.");
        }
        if (subscription.ValueKind != JsonValueKind.String || subscription.GetString() is not { } reference ||
            !SubscriptionQueryService.IsValidCursor(reference))
            throw new InvalidOperationException("Stripe returned an invalid invoice subscription.");
        return reference;
    }
}
