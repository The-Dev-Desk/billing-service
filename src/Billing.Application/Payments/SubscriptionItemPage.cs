namespace Billing.Application.Payments;

/// <summary>Contains one page of provider subscription items.</summary>
/// <param name="Items">The returned subscription items.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
/// <param name="HasPendingUpdate">Whether the subscription has a pending provider update, or null when not reported.</param>
/// <param name="PendingUpdateExpiresAt">The provider-reported pending update expiration, when present.</param>
public sealed record SubscriptionItemPage(IReadOnlyList<SubscriptionItemView> Items, string? NextCursor,
    bool? HasPendingUpdate = null, DateTimeOffset? PendingUpdateExpiresAt = null);
