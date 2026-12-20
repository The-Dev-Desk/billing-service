namespace Billing.Application.Payments;

/// <summary>Describes a provider payment intent without deriving invoice settlement or entitlements.</summary>
/// <param name="Reference">The provider payment intent identifier.</param>
/// <param name="Status">The provider payment intent status.</param>
/// <param name="Currency">The provider's currency code.</param>
/// <param name="Amount">The intended amount in the currency's smallest unit.</param>
/// <param name="AmountReceived">The amount the provider reports as received in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the payment intent.</param>
public sealed record PaymentIntentView(string Reference, string Status, string Currency, long Amount, long AmountReceived, DateTimeOffset CreatedAt);
