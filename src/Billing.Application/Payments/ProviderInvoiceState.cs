namespace Billing.Application.Payments;

/// <summary>Describes a provider's current invoice without deriving entitlements.</summary>
/// <param name="CustomerReference">The provider customer identifier.</param>
/// <param name="Invoice">The provider invoice details.</param>
public sealed record ProviderInvoiceState(string CustomerReference, InvoiceView Invoice);
