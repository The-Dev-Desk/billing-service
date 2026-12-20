namespace Billing.Application.Payments;

/// <summary>Describes a verified Checkout-to-subscription association, not proof of payment or entitlement.</summary>
/// <param name="SessionReference">The completed provider Checkout session.</param>
/// <param name="SubscriptionReference">The provider subscription associated with the session.</param>
/// <param name="Proposal">The original proposed organization and module seats, which may no longer match current quantities.</param>
/// <param name="RefreshedAt">When the provider association was last verified.</param>
/// <param name="PaymentStatus">The last observed Checkout payment status, or null for an older record. It can be stale and is not an entitlement.</param>
public sealed record CheckoutCompletion(string SessionReference, string SubscriptionReference, CheckoutProposal Proposal, DateTimeOffset RefreshedAt,
    string? PaymentStatus = null);
