namespace Billing.Application.Payments;

/// <summary>Describes a provider refund and its verified charge customer without deriving entitlements.</summary>
/// <param name="Reference">The provider refund identifier.</param>
/// <param name="CustomerReference">The customer on the refunded charge.</param>
/// <param name="ChargeReference">The refunded charge identifier.</param>
/// <param name="PaymentIntentReference">The associated payment intent identifier, when present.</param>
/// <param name="Status">The provider refund status.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="Amount">The refund amount in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the refund.</param>
public sealed record ProviderRefundState(string Reference, string CustomerReference, string ChargeReference, string? PaymentIntentReference,
    string Status, string Currency, long Amount, DateTimeOffset CreatedAt);
