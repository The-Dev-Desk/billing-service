using System.Text.Json;
using System.Net;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads bounded subscription pages from Stripe without deriving entitlements.</summary>
public sealed class StripeSubscriptionReader : ISubscriptionReader
{
    private const int PageSize = 25;
    private readonly IStripeClient client;

    /// <summary>Creates a reader using the configured Stripe account.</summary>
    /// <param name="client">The Stripe client for the intended account and environment.</param>
    public StripeSubscriptionReader(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<SubscriptionPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (!SubscriptionQueryService.IsValidCursor(startingAfter))
            throw new ArgumentException("The subscription cursor is invalid.", nameof(startingAfter));
        var page = await new SubscriptionService(client).ListAsync(new SubscriptionListOptions
        {
            Customer = customerReference,
            Status = "all",
            Limit = PageSize,
            StartingAfter = startingAfter
        }, cancellationToken: cancellationToken);
        if (page.Data is null || page.Data.Any(subscription => !string.Equals(subscription.CustomerId, customerReference, StringComparison.Ordinal)))
            throw new InvalidOperationException("Stripe returned a subscription page with an unexpected customer.");
        var subscriptions = page.Data.Select(Map).ToArray();
        var hasMore = StripeResponseFields.RequiredResponseBoolean(page, "has_more");
        if (hasMore && subscriptions.Length == 0)
            throw new InvalidOperationException("Stripe returned an incomplete subscription page without a cursor.");
        return new SubscriptionPage(subscriptions, hasMore ? subscriptions[^1].Reference : null);
    }

    /// <inheritdoc />
    public async Task<SubscriptionItemPage> ListItemsAsync(string customerReference, string subscriptionReference, string? startingAfter,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference) ||
            !SubscriptionQueryService.IsValidItemCursor(startingAfter))
            throw new ArgumentException("The subscription identifier or item cursor is invalid.");
        Subscription subscription;
        try
        {
            subscription = await new SubscriptionService(client).GetAsync(subscriptionReference, cancellationToken: cancellationToken);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && exception.StripeError?.Code == "resource_missing")
        {
            throw new SubscriptionAccessException();
        }
        if (!string.Equals(subscription.Id, subscriptionReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned a different subscription than requested.");
        if (!string.Equals(subscription.CustomerId, customerReference, StringComparison.Ordinal))
            throw new SubscriptionAccessException();
        if (StripeResponseFields.RequiredBoolean(subscription, "livemode"))
            throw new InvalidOperationException("Stripe returned a live-mode subscription.");
        var (pending, expiresAt) = StripePendingSubscriptionUpdate.Read(subscription);
        var page = await new SubscriptionItemService(client).ListAsync(new SubscriptionItemListOptions
        {
            Subscription = subscriptionReference,
            Limit = PageSize,
            StartingAfter = startingAfter
        }, cancellationToken: cancellationToken);
        if (page.Data is null || page.Data.Any(item => !string.Equals(item.Subscription, subscriptionReference, StringComparison.Ordinal)))
            throw new InvalidOperationException("Stripe returned subscription items for an unexpected subscription.");
        var items = page.Data.Select(MapItem).ToArray();
        var hasMore = StripeResponseFields.RequiredResponseBoolean(page, "has_more");
        if (hasMore && items.Length == 0)
            throw new InvalidOperationException("Stripe returned an incomplete subscription item page without a cursor.");
        return new SubscriptionItemPage(items, hasMore ? items[^1].Reference : null, pending, expiresAt);
    }

    /// <summary>Validates and maps a provider subscription without deriving access.</summary>
    /// <param name="subscription">The Stripe subscription.</param>
    /// <returns>The provider subscription observation.</returns>
    internal static SubscriptionView Map(Subscription subscription)
    {
        if (!SubscriptionQueryService.IsValidCursor(subscription.Id) || subscription.Id is null ||
            string.IsNullOrWhiteSpace(subscription.Status) || subscription.Items?.Data is null)
            throw new InvalidOperationException("Stripe returned an incomplete subscription.");
        if (StripeResponseFields.RequiredBoolean(subscription, "livemode"))
            throw new InvalidOperationException("Stripe returned a live-mode subscription.");
        var items = subscription.Items.Data.Select(MapItem).ToArray();
        var (pending, expiresAt) = StripePendingSubscriptionUpdate.Read(subscription);
        return new SubscriptionView(subscription.Id, subscription.Status, StripeResponseFields.RequiredBoolean(subscription, "cancel_at_period_end"),
            subscription.CancelAt, subscription.CanceledAt, subscription.TrialEnd, items, StripeResponseFields.RequiredNestedBoolean(subscription, "items", "has_more"),
            pending, expiresAt);
    }

    private static SubscriptionItemView MapItem(SubscriptionItem item)
    {
        if (item.Id is null || !SubscriptionQueryService.IsValidItemCursor(item.Id) || string.IsNullOrWhiteSpace(item.Price?.Id))
            throw new InvalidOperationException("Stripe returned a subscription item without a valid identifier or price.");
        // The SDK exposes quantity as a non-nullable long, conflating missing values with zero.
        var raw = item.RawJsonElement;
        if (raw is null || raw.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Stripe returned a subscription item without readable source data.");
        long? value = null;
        if (raw.Value.TryGetProperty("quantity", out var quantity) && quantity.ValueKind != JsonValueKind.Null)
        {
            if (quantity.ValueKind != JsonValueKind.Number || !quantity.TryGetInt64(out var number) || number < 0)
                throw new InvalidOperationException("Stripe returned a subscription item with an invalid quantity.");
            value = number;
        }
        var start = OptionalTimestamp(raw.Value, "current_period_start");
        var end = OptionalTimestamp(raw.Value, "current_period_end");
        if (start is not null && end is not null && end < start)
            throw new InvalidOperationException("Stripe returned a subscription item with an invalid billing period.");
        return new SubscriptionItemView(item.Id, item.Price.Id, value, start, end);
    }

    private static DateTimeOffset? OptionalTimestamp(JsonElement raw, string name)
    {
        if (!raw.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt64(out var value) || value < 0)
            throw new InvalidOperationException("Stripe returned an invalid subscription item timestamp.");
        return DateTimeOffset.FromUnixTimeSeconds(value);
    }
}
