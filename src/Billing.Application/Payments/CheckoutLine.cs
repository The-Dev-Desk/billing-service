namespace Billing.Application.Payments;

/// <summary>Describes a server-resolved recurring price and quantity.</summary>
/// <param name="PriceReference">The payment provider's configured price identifier.</param>
/// <param name="Quantity">The number of seats to purchase.</param>
public sealed record CheckoutLine(string PriceReference, long Quantity);
