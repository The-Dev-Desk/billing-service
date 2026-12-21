using System.Globalization;
using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Describes a subscription invoice line without inferring an entitlement.</summary>
/// <param name="Reference">The Stripe invoice line identifier.</param>
/// <param name="ItemReference">The Stripe subscription item identifier.</param>
/// <param name="InvoiceItemReference">The originating invoice item, when Stripe identifies one.</param>
/// <param name="PriceReference">The Stripe price identifier.</param>
/// <param name="Quantity">The integral line quantity.</param>
/// <param name="Amount">The signed amount in the invoice currency's minor unit.</param>
/// <param name="IsProration">Whether Stripe identifies the line as a proration.</param>
/// <param name="PeriodStart">The start of the line's billing period.</param>
/// <param name="PeriodEnd">The end of the line's billing period.</param>
internal sealed record SeatInvoiceLine(string Reference, string ItemReference, string? InvoiceItemReference, string PriceReference, long Quantity,
    long Amount, bool IsProration, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd);

/// <summary>Describes a complete bounded observation of an owned invoice and its lines.</summary>
/// <remarks>The reads are not atomic and do not establish paid capacity or authorize access.</remarks>
/// <param name="Invoice">The observed invoice.</param>
/// <param name="Lines">The subscription-item lines.</param>
/// <param name="HasOtherLines">Whether any invoice-item lines were present.</param>
internal sealed record SeatInvoiceObservation(InvoiceView Invoice, IReadOnlyList<SeatInvoiceLine> Lines, bool HasOtherLines);

/// <summary>Reads bounded test-mode invoice observations for future subscription reconciliation.</summary>
/// <remarks>This source is not registered or exposed and does not decide access.</remarks>
internal sealed class StripeSeatInvoiceLineSource
{
    private const int PageSize = 100;
    private readonly IStripeClient client;

    /// <summary>Creates a test-mode-only invoice-line source.</summary>
    /// <param name="client">The configured Stripe client.</param>
    internal StripeSeatInvoiceLineSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        StripeOperationHelpers.RequireTestClient(client);
    }

    /// <summary>Reads an invoice and a complete bounded page of its lines.</summary>
    /// <param name="customerReference">The expected Stripe customer.</param>
    /// <param name="subscriptionReference">The expected Stripe subscription.</param>
    /// <param name="invoiceReference">The Stripe invoice to observe.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The observation, not an access grant.</returns>
    internal async Task<SeatInvoiceObservation> GetAsync(string customerReference, string subscriptionReference,
        string invoiceReference, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference) || customerReference != customerReference.Trim())
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(subscriptionReference));
        if (invoiceReference is null || !InvoiceQueryService.IsValidCursor(invoiceReference))
            throw new ArgumentException("A valid invoice reference is required.", nameof(invoiceReference));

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

        var page = await new InvoiceLineItemService(client).ListAsync(invoiceReference,
            new InvoiceLineItemListOptions { Limit = PageSize }, cancellationToken: timeout.Token);
        if (string.IsNullOrEmpty(page.StripeResponse?.Content))
            throw new InvalidOperationException("Stripe returned an invoice-line page without readable source data.");
        using var document = JsonDocument.Parse(page.StripeResponse.Content);
        var root = document.RootElement;
        if (StripeResponseFields.RequiredBoolean(root, "has_more") || !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array || page.Data is null || data.GetArrayLength() != page.Data.Count || page.Data.Count > PageSize)
            throw new InvalidOperationException("Stripe returned an incomplete invoice-line page.");

        var references = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<SeatInvoiceLine>();
        var hasOtherLines = false;
        foreach (var line in page.Data)
        {
            if (line.Id is null || !ProviderCursor.IsValid(line.Id, "il_") || !references.Add(line.Id) ||
                !string.Equals(line.Object, "line_item", StringComparison.Ordinal) ||
                !string.Equals(line.Invoice, invoiceReference, StringComparison.Ordinal) || StripeResponseFields.RequiredBoolean(line, "livemode") ||
                line.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw)
                throw new InvalidOperationException("Stripe returned an invalid invoice line.");

            var parent = RequiredObject(raw, "parent");
            var parentType = RequiredString(parent, "type");
            if (parentType == "invoice_item_details")
            {
                _ = RequiredObject(parent, "invoice_item_details");
                hasOtherLines = true;
                continue;
            }
            if (parentType != "subscription_item_details")
                throw new InvalidOperationException("Stripe returned an unsupported invoice line parent.");

            var details = RequiredObject(parent, "subscription_item_details");
            var item = RequiredIdentifier(details, "subscription_item", "si_");
            if (!string.Equals(RequiredIdentifier(details, "subscription", "sub_"), subscriptionReference, StringComparison.Ordinal))
                throw new InvalidOperationException("Stripe returned a line for a different subscription.");
            if (!details.TryGetProperty("invoice_item", out var invoiceItemValue))
                throw new InvalidOperationException("Stripe returned incomplete invoice item origin data.");
            var invoiceItem = invoiceItemValue.ValueKind == JsonValueKind.Null ? null : RequiredIdentifier(details, "invoice_item", "ii_");
            var pricing = RequiredObject(raw, "pricing");
            if (RequiredString(pricing, "type") != "price_details")
                throw new InvalidOperationException("Stripe returned unsupported invoice line pricing.");
            var price = RequiredIdentifier(RequiredObject(pricing, "price_details"), "price", "price_");
            var quantity = StripeResponseFields.RequiredNonnegativeInteger(raw, "quantity");
            var quantityDecimal = RequiredString(raw, "quantity_decimal");
            if (!decimal.TryParse(quantityDecimal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var decimalQuantity) ||
                decimalQuantity != quantity)
                throw new InvalidOperationException("Stripe returned a non-integral or inconsistent invoice line quantity.");
            if (!raw.TryGetProperty("amount", out var amountValue) || amountValue.ValueKind != JsonValueKind.Number || !amountValue.TryGetInt64(out var amount))
                throw new InvalidOperationException("Stripe returned an invalid invoice line amount.");
            var period = RequiredObject(raw, "period");
            var start = StripeResponseFields.RequiredTimestamp(period, "start");
            var end = StripeResponseFields.RequiredTimestamp(period, "end");
            if (end < start)
                throw new InvalidOperationException("Stripe returned an invalid invoice line period.");
            lines.Add(new SeatInvoiceLine(line.Id, item, invoiceItem, price, quantity, amount,
                StripeResponseFields.RequiredBoolean(details, "proration"), start, end));
        }
        return new SeatInvoiceObservation(view, lines, hasOtherLines);
    }

    private static JsonElement RequiredObject(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Stripe returned incomplete invoice line data.");
        return value;
    }

    private static string RequiredString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text)
            throw new InvalidOperationException("Stripe returned incomplete invoice line data.");
        return text;
    }

    private static string RequiredIdentifier(JsonElement parent, string name, string prefix)
    {
        var identifier = RequiredString(parent, name);
        if (!ProviderCursor.IsValid(identifier, prefix))
            throw new InvalidOperationException("Stripe returned an invalid invoice line identifier.");
        return identifier;
    }
}
