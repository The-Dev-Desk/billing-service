using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Requests test-mode Stripe invoice previews without modifying subscriptions.</summary>
public sealed class StripeSubscriptionChangePreviewSource : ISubscriptionChangePreviewSource
{
    private readonly IStripeClient client;
    private readonly TimeProvider clock;

    /// <summary>Creates a preview source using the configured Stripe account.</summary>
    /// <param name="client">The configured Stripe client.</param>
    /// <param name="clock">The preview clock.</param>
    public StripeSubscriptionChangePreviewSource(IStripeClient client, TimeProvider clock)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async Task<SubscriptionChangePreview> PreviewAsync(string customerReference, string subscriptionReference,
        IReadOnlyList<SubscriptionChangeItem> items, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference) || subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A customer and valid subscription reference are required.");
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count is 0 or > 20 || items.Any(item => item is null ||
            (item.Deleted && (item.ItemReference is null || item.PriceReference is not null || item.Quantity is not null)) ||
            (!item.Deleted && ((item.ItemReference is null) == (item.PriceReference is null) || item.Quantity is null or <= 0)) ||
            !SubscriptionQueryService.IsValidItemCursor(item.ItemReference) || !ProviderCursor.IsValid(item.PriceReference, "price_")))
            throw new ArgumentException("Valid, bounded subscription item modifications are required.", nameof(items));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var invoice = await new InvoiceService(client).CreatePreviewAsync(new InvoiceCreatePreviewOptions
        {
            Customer = customerReference,
            Subscription = subscriptionReference,
            SubscriptionDetails = new InvoiceSubscriptionDetailsOptions
            {
                ProrationBehavior = StripeSubscriptionChangeSubmission.ProrationBehavior,
                Items = items.Select(item => new InvoiceSubscriptionDetailsItemOptions
                {
                    Id = item.ItemReference,
                    Price = item.PriceReference,
                    Quantity = item.Quantity,
                    Deleted = item.Deleted ? true : null
                }).ToList()
            }
        }, cancellationToken: timeout.Token);
        if (!string.Equals(invoice.CustomerId, customerReference, StringComparison.Ordinal) ||
            StripeResponseFields.RequiredBoolean(invoice, "livemode") ||
            invoice.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
            !string.Equals(StripeInvoiceReader.ReadSubscriptionReference(raw), subscriptionReference, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(invoice.Currency) || invoice.Currency.Length > 16 || invoice.Currency != invoice.Currency.Trim() ||
            !raw.TryGetProperty("total", out var totalProperty) || totalProperty.ValueKind != JsonValueKind.Number ||
            !totalProperty.TryGetInt64(out var total))
            throw new InvalidOperationException("Stripe returned an invalid subscription change preview.");
        return new SubscriptionChangePreview(subscriptionReference, invoice.Currency,
            StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_due"), total, clock.GetUtcNow());
    }
}
