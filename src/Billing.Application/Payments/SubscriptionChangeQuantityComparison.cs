namespace Billing.Application.Payments;

/// <summary>Compares current provider price totals with a saved change basis and proposal.</summary>
/// <remarks>A match does not prove which operation caused the state, payment, application, or entitlement.</remarks>
/// <param name="OperationId">The journaled change operation.</param>
/// <param name="SubscriptionReference">The recorded provider subscription.</param>
/// <param name="MatchesBaseline">Whether current price totals match the saved pre-change totals, or null when incomplete.</param>
/// <param name="MatchesProposed">Whether current price totals match the saved desired totals, or null when incomplete.</param>
/// <param name="IncompleteReason">Why quantities could not be compared, or null when complete.</param>
/// <param name="HasPendingUpdate">Whether the provider reports a pending update, or null when unreported.</param>
/// <param name="PendingUpdateExpiresAt">The provider-reported pending update expiration, if any.</param>
/// <param name="ComparedAt">When the comparison was completed.</param>
public sealed record SubscriptionChangeQuantityComparison(Guid OperationId, string SubscriptionReference, bool? MatchesBaseline,
    bool? MatchesProposed, string? IncompleteReason, bool? HasPendingUpdate, DateTimeOffset? PendingUpdateExpiresAt, DateTimeOffset ComparedAt);
