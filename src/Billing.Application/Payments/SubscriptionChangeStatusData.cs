using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Contains journal data for internal change-status authorization, not a public response.</summary>
/// <param name="OperationId">The stable operation identifier.</param>
/// <param name="SessionReference">The associated Checkout session.</param>
/// <param name="SubscriptionReference">The associated provider subscription.</param>
/// <param name="CustomerReference">The journaled provider customer.</param>
/// <param name="ProposedItems">The desired organization-module purchases.</param>
/// <param name="BaselineLines">The saved provider price totals before the proposed change.</param>
/// <param name="DesiredLines">The desired provider price totals.</param>
/// <param name="CreatedAt">When the operation was first recorded.</param>
/// <param name="SubmittedAt">When a provider response was recorded, if any.</param>
/// <param name="Acknowledgement">The limited response observation, if a response was recorded.</param>
public sealed record SubscriptionChangeStatusData(Guid OperationId, string SessionReference, string SubscriptionReference,
    string CustomerReference, IReadOnlyList<ModulePurchase> ProposedItems, IReadOnlyList<CheckoutLine> BaselineLines,
    IReadOnlyList<CheckoutLine> DesiredLines, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, SubscriptionChangeAcknowledgement? Acknowledgement);
