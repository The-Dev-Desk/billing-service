using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads bounded Stripe invoice-payment pages after checking invoice ownership.</summary>
public sealed class StripeInvoicePaymentReader : IInvoicePaymentReader
{
    private const int PageSize = 25;
    private readonly IStripeClient client;

    /// <summary>Creates a reader using the configured Stripe account.</summary>
    /// <param name="client">The configured Stripe client.</param>
    public StripeInvoicePaymentReader(IStripeClient client) => this.client = client ?? throw new ArgumentNullException(nameof(client));

    /// <inheritdoc />
    public async Task<InvoicePaymentPage> ListAsync(string customerReference, string invoiceReference, string? startingAfter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (invoiceReference is null || !InvoiceQueryService.IsValidCursor(invoiceReference) || !InvoicePaymentQueryService.IsValidCursor(startingAfter))
            throw new ArgumentException("The invoice reference or payment cursor is invalid.");
        Invoice invoice;
        try
        {
            invoice = await new InvoiceService(client).GetAsync(invoiceReference, cancellationToken: cancellationToken);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && exception.StripeError?.Code == "resource_missing")
        {
            throw new InvoiceAccessException();
        }
        if (!string.Equals(invoice.Id, invoiceReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned a different invoice than requested.");
        if (!string.Equals(invoice.CustomerId, customerReference, StringComparison.Ordinal))
            throw new InvoiceAccessException();
        if (StripeResponseFields.RequiredBoolean(invoice, "livemode"))
            throw new InvalidOperationException("Stripe returned a live-mode invoice.");
        var page = await new InvoicePaymentService(client).ListAsync(new InvoicePaymentListOptions
        {
            Invoice = invoiceReference, Limit = PageSize, StartingAfter = startingAfter
        }, cancellationToken: cancellationToken);
        if (page.Data is null || page.Data.Count > PageSize || page.Data.Any(item => !string.Equals(item.InvoiceId, invoiceReference, StringComparison.Ordinal)))
            throw new InvalidOperationException("Stripe returned invoice payments for an unexpected invoice.");
        var items = page.Data.Select(Map).ToArray();
        var hasMore = StripeResponseFields.RequiredResponseBoolean(page, "has_more");
        if (hasMore && items.Length == 0)
            throw new InvalidOperationException("Stripe returned an incomplete invoice-payment page without a cursor.");
        return new InvoicePaymentPage(items, hasMore ? items[^1].Reference : null);
    }

    private static InvoicePaymentView Map(InvoicePayment item)
    {
        if (item.Id is null || !InvoicePaymentQueryService.IsValidCursor(item.Id) ||
            item.Status is not ("open" or "paid" or "canceled") || string.IsNullOrWhiteSpace(item.Currency) ||
            item.Currency.Length > 16 || item.Currency != item.Currency.Trim() ||
            StripeResponseFields.RequiredBoolean(item, "livemode") ||
            item.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
            !raw.TryGetProperty("amount_paid", out var paid) || !raw.TryGetProperty("payment", out var payment) ||
            payment.ValueKind != JsonValueKind.Object || !payment.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Stripe returned an incomplete invoice payment.");
        var requested = StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_requested");
        var amountPaid = paid.ValueKind == JsonValueKind.Null ? (long?)null : StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_paid");
        var created = StripeResponseFields.RequiredTimestamp(raw, "created");
        var paymentType = type.GetString();
        var prefix = paymentType switch
        {
            "payment_intent" => "pi_",
            "payment_record" => "pr_",
            "charge" => "ch_",
            _ => throw new InvalidOperationException("Stripe returned an unsupported invoice payment type.")
        };
        if (!payment.TryGetProperty(paymentType!, out var reference))
            throw new InvalidOperationException("Stripe returned an invoice payment without an associated payment.");
        if (reference.ValueKind == JsonValueKind.Object && !reference.TryGetProperty("id", out reference))
            throw new InvalidOperationException("Stripe returned an invalid invoice payment association.");
        if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not { } paymentReference ||
            !ProviderCursor.IsValid(paymentReference, prefix))
            throw new InvalidOperationException("Stripe returned an invalid invoice payment association.");
        return new InvoicePaymentView(item.Id, item.Status, item.Currency, requested, amountPaid, paymentType!, paymentReference, created);
    }
}
