using System.Text.Json;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads the provider's pending subscription update without treating omitted data as absent.</summary>
internal static class StripePendingSubscriptionUpdate
{
    /// <summary>Reads the pending-update state and expiration from raw subscription data.</summary>
    /// <param name="subscription">The provider subscription.</param>
    /// <returns>Whether an update is pending, and its expiration when present.</returns>
    internal static (bool? Pending, DateTimeOffset? ExpiresAt) Read(Subscription subscription)
    {
        if (subscription.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw)
            throw new InvalidOperationException("Stripe returned a subscription without readable source data.");
        if (!raw.TryGetProperty("pending_update", out var pending))
            return (null, null);
        if (pending.ValueKind == JsonValueKind.Null)
            return (false, null);
        if (pending.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Stripe returned an invalid pending subscription update.");
        return (true, StripeResponseFields.RequiredTimestamp(pending, "expires_at"));
    }
}
