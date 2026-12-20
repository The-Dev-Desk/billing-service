namespace Billing.Application.Payments;

/// <summary>Describes current provider subscription state; it is not an entitlement decision.</summary>
/// <param name="Reference">The provider subscription identifier.</param>
/// <param name="Status">The provider's current status.</param>
/// <param name="CancelAtPeriodEnd">Whether cancellation is scheduled at the period end.</param>
/// <param name="CancelAt">The scheduled cancellation time, if any.</param>
/// <param name="CanceledAt">When cancellation was requested or performed, if any.</param>
/// <param name="TrialEnd">The trial end, if any.</param>
/// <param name="Items">The included provider items, not organization allocations.</param>
/// <param name="ItemsHaveMore">Whether the provider returned only part of the item list.</param>
/// <param name="HasPendingUpdate">Whether a provider update is pending, or null when not reported.</param>
/// <param name="PendingUpdateExpiresAt">The provider-reported pending update expiration, when present.</param>
public sealed record SubscriptionView(string Reference, string Status, bool CancelAtPeriodEnd, DateTime? CancelAt,
    DateTime? CanceledAt, DateTime? TrialEnd, IReadOnlyList<SubscriptionItemView> Items, bool ItemsHaveMore,
    bool? HasPendingUpdate = null, DateTimeOffset? PendingUpdateExpiresAt = null);
