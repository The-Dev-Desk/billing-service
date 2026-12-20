namespace Billing.Application.Payments;

/// <summary>Contains a subscription change submission claim.</summary>
/// <param name="Status">The claim outcome.</param>
/// <param name="LeaseId">The fencing identifier when acquired.</param>
public sealed record SubscriptionChangeClaim(SubscriptionChangeClaimStatus Status, Guid? LeaseId = null);
