namespace Billing.Application.Payments;

/// <summary>Describes a provider subscription item without assigning it to an organization.</summary>
/// <param name="Reference">The Stripe subscription item identifier.</param>
/// <param name="PriceReference">The Stripe price identifier.</param>
/// <param name="Quantity">The provider quantity, or null when the provider does not specify one.</param>
/// <param name="CurrentPeriodStart">The current item billing period start, if provided.</param>
/// <param name="CurrentPeriodEnd">The current item billing period end, if provided.</param>
public sealed record SubscriptionItemView(string Reference, string PriceReference, long? Quantity,
    DateTimeOffset? CurrentPeriodStart, DateTimeOffset? CurrentPeriodEnd);
