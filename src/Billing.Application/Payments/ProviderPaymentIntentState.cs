namespace Billing.Application.Payments;

/// <summary>Describes a provider's current payment intent without deriving entitlements.</summary>
/// <param name="CustomerReference">The provider customer identifier.</param>
/// <param name="PaymentIntent">The provider payment intent details.</param>
public sealed record ProviderPaymentIntentState(string CustomerReference, PaymentIntentView PaymentIntent);
