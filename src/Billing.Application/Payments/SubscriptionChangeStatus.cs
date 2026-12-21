using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Describes a journaled subscription change attempt, not its payment or application outcome.</summary>
/// <param name="OperationId">The stable change operation identifier.</param>
/// <param name="SessionReference">The recorded Checkout session used to associate the subscription.</param>
/// <param name="SubscriptionReference">The recorded provider subscription.</param>
/// <param name="ProposedItems">The desired organization-module purchases, not current allocations or entitlements.</param>
/// <param name="CreatedAt">When the operation was first journaled.</param>
/// <param name="SubmittedAt">When a provider response was recorded, or null if none was recorded.</param>
/// <param name="ObservedPendingUpdate">Whether an update was pending in that response, or null if unreported or no response was recorded.</param>
/// <param name="ObservedPendingUpdateExpiresAt">The reported expiration in that response, if any.</param>
/// <param name="ObservedPendingMarkerMatches">Whether reported pending-update metadata contained this operation's marker, or null if unknown or not applicable.</param>
/// <param name="ObservedInvoiceCreationEvents">The count of matching stored invoice-created events, capped at two; zero does not prove no invoice exists.</param>
/// <param name="Invoice">The current provider invoice when exactly one matching event was stored; null does not prove no invoice exists.</param>
public sealed record SubscriptionChangeStatus(Guid OperationId, string SessionReference, string SubscriptionReference,
    IReadOnlyList<ModulePurchase> ProposedItems, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt,
    bool? ObservedPendingUpdate, DateTimeOffset? ObservedPendingUpdateExpiresAt, bool? ObservedPendingMarkerMatches, int ObservedInvoiceCreationEvents,
    SubscriptionChangeInvoice? Invoice);
