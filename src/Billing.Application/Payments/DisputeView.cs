namespace Billing.Application.Payments;

/// <summary>Describes a reconciled provider dispute without deriving entitlements.</summary>
/// <param name="Reference">The provider dispute identifier.</param>
/// <param name="ChargeReference">The disputed provider charge identifier.</param>
/// <param name="PaymentIntentReference">The associated payment intent identifier, when present.</param>
/// <param name="Status">The provider dispute status at the last refresh.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="Amount">The disputed amount in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the dispute.</param>
/// <param name="EvidenceDueUnixSeconds">The provider evidence deadline as Unix seconds; zero means no response is permitted, and null means none was supplied.</param>
/// <param name="RefreshedAt">When Billing last reconciled the provider dispute.</param>
public sealed record DisputeView(string Reference, string ChargeReference, string? PaymentIntentReference, string Status, string Currency,
    long Amount, DateTimeOffset CreatedAt, long? EvidenceDueUnixSeconds, DateTimeOffset RefreshedAt);
