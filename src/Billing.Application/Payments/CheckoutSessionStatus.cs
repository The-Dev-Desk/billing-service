namespace Billing.Application.Payments;

/// <summary>Describes a provider's current Checkout session without granting entitlements.</summary>
/// <param name="Reference">The provider Checkout session identifier.</param>
/// <param name="Status">The provider session status.</param>
/// <param name="PaymentStatus">The provider's current payment status for the session.</param>
/// <param name="SubscriptionReference">The provider subscription identifier, when present.</param>
public sealed record CheckoutSessionStatus(string Reference, string Status, string PaymentStatus, string? SubscriptionReference);
