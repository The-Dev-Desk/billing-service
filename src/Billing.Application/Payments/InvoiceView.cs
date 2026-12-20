namespace Billing.Application.Payments;

/// <summary>Describes a provider invoice without deriving organization allocations or entitlements.</summary>
/// <param name="Reference">The provider invoice identifier.</param>
/// <param name="Number">The invoice number, when assigned.</param>
/// <param name="Status">The provider invoice status.</param>
/// <param name="Currency">The provider's currency code.</param>
/// <param name="AmountDue">The amount due in the currency's smallest unit.</param>
/// <param name="AmountPaid">The amount paid in the currency's smallest unit.</param>
/// <param name="CreatedAt">When the provider created the invoice.</param>
/// <param name="HostedUrl">The sensitive provider-hosted invoice URL, if available.</param>
/// <param name="SubscriptionReference">The provider subscription identifier when supplied; null is not proof the invoice has no subscription.</param>
public sealed record InvoiceView(string Reference, string? Number, string Status, string Currency, long AmountDue,
    long AmountPaid, DateTimeOffset CreatedAt, Uri? HostedUrl, string? SubscriptionReference = null);
