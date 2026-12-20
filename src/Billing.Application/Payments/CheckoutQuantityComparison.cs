namespace Billing.Application.Payments;

/// <summary>Compares current provider price quantities with the original Checkout request, without determining payment or access.</summary>
/// <param name="SessionReference">The completed Checkout session identifier.</param>
/// <param name="SubscriptionReference">The associated provider subscription identifier.</param>
/// <param name="MatchesOriginal">Whether all current price quantities match the original request, or null when the comparison is incomplete.</param>
/// <param name="IncompleteReason">Why the comparison is incomplete, or null when it is complete.</param>
/// <param name="ComparedAt">When the provider item page was read.</param>
public sealed record CheckoutQuantityComparison(string SessionReference, string SubscriptionReference, bool? MatchesOriginal,
    string? IncompleteReason, DateTimeOffset ComparedAt);
