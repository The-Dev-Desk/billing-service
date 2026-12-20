namespace Billing.Application.Payments;

/// <summary>Describes a journaled subscription change for internal recovery.</summary>
/// <remarks>The request data is sensitive. An acknowledgement is not proof of application, payment, or entitlements.</remarks>
/// <param name="BillingAccountId">The paying account.</param>
/// <param name="OperationId">The stable operation identifier.</param>
/// <param name="SubscriptionReference">The recorded provider subscription.</param>
/// <param name="RequestData">The original canonical server-resolved parameters.</param>
/// <param name="CreatedAt">When the operation was first recorded.</param>
/// <param name="LeaseExpiresAt">When the active lease expires, if a lease is recorded.</param>
/// <param name="SubmittedAt">When a provider response was recorded, if any.</param>
/// <param name="Acknowledgement">The limited response observation, or null when no response is recorded.</param>
public sealed record SubscriptionChangeJournalEntry(Guid BillingAccountId, Guid OperationId, string SubscriptionReference,
    string RequestData, DateTimeOffset CreatedAt, DateTimeOffset? LeaseExpiresAt, DateTimeOffset? SubmittedAt,
    SubscriptionChangeAcknowledgement? Acknowledgement);
