namespace Billing.Application.Payments;

/// <summary>Describes limited provider state observed in a subscription change response.</summary>
/// <remarks>This observation does not establish that the change applied, created the latest invoice, or was paid.</remarks>
/// <param name="HasPendingUpdate">Whether an update was pending, or null if the field was omitted.</param>
/// <param name="PendingUpdateExpiresAt">The provider-reported pending update expiration, if present.</param>
/// <param name="LatestInvoiceReported">Whether the response included the latest invoice field.</param>
/// <param name="LatestInvoiceReference">The observed latest invoice, or null if none was reported.</param>
/// <param name="PendingMarkerMatches">Whether reported pending-update metadata contains this operation marker, or null if unknown or not applicable.</param>
public sealed record SubscriptionChangeAcknowledgement(bool? HasPendingUpdate, DateTimeOffset? PendingUpdateExpiresAt,
    bool LatestInvoiceReported, string? LatestInvoiceReference, bool? PendingMarkerMatches = null);
