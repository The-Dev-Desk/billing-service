using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Validates test-mode Stripe prices for compatible licensed recurring quantities.</summary>
public sealed class StripeCheckoutPriceValidator : ICheckoutPriceValidator
{
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);
    private readonly IStripeClient client;

    /// <summary>Creates a validator for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeCheckoutPriceValidator(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task ValidateAsync(IReadOnlyCollection<string> priceReferences, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(priceReferences);
        if (priceReferences.Count is < 1 or > CheckoutDraft.MaximumItems ||
            priceReferences.Any(reference => reference is null || !ProviderCursor.IsValid(reference, "price_")) ||
            priceReferences.Distinct(StringComparer.Ordinal).Count() != priceReferences.Count)
            throw new ArgumentException("Distinct provider price identifiers are required.", nameof(priceReferences));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        string? currency = null;
        string? interval = null;
        long intervalCount = 0;
        foreach (var reference in priceReferences)
        {
            Price price;
            try
            {
                price = await new PriceService(client).GetAsync(reference, cancellationToken: timeout.Token);
            }
            catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
            {
                throw new CheckoutPriceConfigurationException();
            }
            try
            {
                if (!string.Equals(price.Id, reference, StringComparison.Ordinal) || !StripeResponseFields.RequiredBoolean(price, "active") ||
                    StripeResponseFields.RequiredBoolean(price, "livemode") || price.Type != "recurring" ||
                    price.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
                    !raw.TryGetProperty("transform_quantity", out var transform) || transform.ValueKind != JsonValueKind.Null ||
                    string.IsNullOrWhiteSpace(price.Currency) || price.Currency.Length > 16 || price.Currency != price.Currency.Trim() ||
                    price.Recurring is null || price.Recurring.UsageType != "licensed" ||
                    price.Recurring.Interval is not ("day" or "week" or "month" or "year") || price.Recurring.IntervalCount <= 0)
                    throw new CheckoutPriceConfigurationException();
                if (currency is not null && (!string.Equals(currency, price.Currency, StringComparison.Ordinal) ||
                    !string.Equals(interval, price.Recurring.Interval, StringComparison.Ordinal) || intervalCount != price.Recurring.IntervalCount))
                    throw new CheckoutPriceConfigurationException();
                currency = price.Currency;
                interval = price.Recurring.Interval;
                intervalCount = price.Recurring.IntervalCount;
            }
            catch (InvalidOperationException)
            {
                throw new CheckoutPriceConfigurationException();
            }
        }
    }
}
