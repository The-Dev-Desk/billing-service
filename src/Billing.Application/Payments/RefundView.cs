namespace Billing.Application.Payments;

/// <summary>Describes a reconciled provider refund without deriving entitlements.</summary>
/// <param name="Reference">The provider refund identifier.</param>
/// <param name="ChargeReference">The provider charge identifier.</param>
/// <param name="PaymentIntentReference">The associated payment intent identifier, when present.</param>
/// <param name="Status">The provider refund status at the last refresh.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="Amount">The refund amount in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the refund.</param>
/// <param name="RefreshedAt">When Billing last reconciled the provider refund.</param>
public sealed record RefundView(string Reference, string ChargeReference, string? PaymentIntentReference, string Status, string Currency,
    long Amount, DateTimeOffset CreatedAt, DateTimeOffset RefreshedAt);
