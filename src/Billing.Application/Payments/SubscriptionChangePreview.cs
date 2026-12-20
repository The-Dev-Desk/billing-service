namespace Billing.Application.Payments;

/// <summary>Describes a provider invoice estimate, not an invoice, charge, subscription change, or entitlement.</summary>
/// <param name="SubscriptionReference">The provider subscription being previewed.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="AmountDue">The estimated amount due in the currency's smallest unit.</param>
/// <param name="Total">The estimated total in the currency's smallest unit, which may be negative.</param>
/// <param name="PreviewedAt">When the provider estimate was read.</param>
public sealed record SubscriptionChangePreview(string SubscriptionReference, string Currency, long AmountDue, long Total, DateTimeOffset PreviewedAt);
