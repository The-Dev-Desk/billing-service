using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads bounded test-mode payment intent pages from Stripe.</summary>
public sealed class StripePaymentIntentReader : IPaymentIntentReader
{
    private const int PageSize = 25;
    private readonly IStripeClient client;

    /// <summary>Creates a reader using the configured Stripe account.</summary>
    /// <param name="client">The Stripe client for the intended account and environment.</param>
    public StripePaymentIntentReader(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<PaymentIntentPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (!PaymentIntentQueryService.IsValidCursor(startingAfter))
            throw new ArgumentException("The payment intent cursor is invalid.", nameof(startingAfter));
        var page = await new PaymentIntentService(client).ListAsync(new PaymentIntentListOptions
        {
            Customer = customerReference,
            Limit = PageSize,
            StartingAfter = startingAfter
        }, cancellationToken: cancellationToken);
        if (page.Data is null || page.Data.Any(intent => !string.Equals(intent.CustomerId, customerReference, StringComparison.Ordinal)))
            throw new InvalidOperationException("Stripe returned a payment intent page with an unexpected customer.");
        var intents = page.Data.Select(Map).ToArray();
        var hasMore = StripeResponseFields.RequiredResponseBoolean(page, "has_more");
        if (hasMore && intents.Length == 0)
            throw new InvalidOperationException("Stripe returned an incomplete payment intent page without a cursor.");
        return new PaymentIntentPage(intents, hasMore ? intents[^1].Reference : null);
    }

    /// <summary>Validates and maps a provider payment intent without deriving entitlements.</summary>
    /// <param name="intent">The Stripe payment intent.</param>
    /// <returns>The validated payment intent view.</returns>
    internal static PaymentIntentView Map(PaymentIntent intent)
    {
        if (intent.Id is null || !PaymentIntentQueryService.IsValidCursor(intent.Id) ||
            string.IsNullOrWhiteSpace(intent.Status) || intent.Status.Length > 64 || intent.Status != intent.Status.Trim() ||
            string.IsNullOrWhiteSpace(intent.Currency) || intent.Currency.Length > 16 || intent.Currency != intent.Currency.Trim() ||
            intent.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw)
            throw new InvalidOperationException("Stripe returned an incomplete payment intent.");
        if (StripeResponseFields.RequiredBoolean(intent, "livemode"))
            throw new InvalidOperationException("Stripe returned a live-mode payment intent.");
        return new PaymentIntentView(intent.Id, intent.Status, intent.Currency,
            StripeResponseFields.RequiredNonnegativeInteger(raw, "amount"),
            StripeResponseFields.RequiredNonnegativeInteger(raw, "amount_received"),
            StripeResponseFields.RequiredTimestamp(raw, "created"));
    }
}
