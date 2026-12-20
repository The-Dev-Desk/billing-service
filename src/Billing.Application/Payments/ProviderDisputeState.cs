namespace Billing.Application.Payments;

/// <summary>Describes a provider dispute and its verified charge customer without deriving entitlements.</summary>
/// <param name="Reference">The provider dispute identifier.</param>
/// <param name="CustomerReference">The customer on the disputed charge.</param>
/// <param name="ChargeReference">The disputed charge identifier.</param>
/// <param name="PaymentIntentReference">The associated payment intent identifier, when present.</param>
/// <param name="Status">The provider dispute status.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="Amount">The disputed amount in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the dispute.</param>
/// <param name="EvidenceDueUnixSeconds">The provider deadline as Unix seconds; zero means no response is allowed, and null means no deadline was supplied.</param>
public sealed record ProviderDisputeState(string Reference, string CustomerReference, string ChargeReference, string? PaymentIntentReference,
    string Status, string Currency, long Amount, DateTimeOffset CreatedAt, long? EvidenceDueUnixSeconds);
