namespace Billing.Application.Payments;

/// <summary>Contains one page of current provider subscriptions.</summary>
/// <param name="Subscriptions">The returned subscriptions.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
public sealed record SubscriptionPage(IReadOnlyList<SubscriptionView> Subscriptions, string? NextCursor);
