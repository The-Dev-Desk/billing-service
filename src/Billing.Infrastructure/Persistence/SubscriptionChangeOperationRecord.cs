namespace Billing.Infrastructure.Persistence;

/// <summary>Persists one unresolved subscription change submission and its lease.</summary>
internal sealed class SubscriptionChangeOperationRecord
{
    /// <summary>Gets or sets the payer identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the stable operation identifier.</summary>
    public Guid OperationId { get; set; }

    /// <summary>Gets or sets the recorded subscription identifier.</summary>
    public string SubscriptionReference { get; set; } = string.Empty;

    /// <summary>Gets or sets canonical server-resolved parameters.</summary>
    public string RequestData { get; set; } = string.Empty;

    /// <summary>Gets or sets when the operation was first recorded.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets the current fencing identifier.</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>Gets or sets when the current lease expires.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>Gets or sets when a provider response was recorded, without implying application or payment.</summary>
    public DateTimeOffset? SubmittedAt { get; set; }

    /// <summary>Gets or sets the observed pending-update state, or null when omitted.</summary>
    public bool? ObservedHasPendingUpdate { get; set; }

    /// <summary>Gets or sets the observed pending-update expiration.</summary>
    public DateTimeOffset? ObservedPendingUpdateExpiresAt { get; set; }

    /// <summary>Gets or sets whether reported pending metadata contained the operation marker.</summary>
    public bool? ObservedPendingMarkerMatches { get; set; }

    /// <summary>Gets or sets whether the latest-invoice field was reported.</summary>
    public bool ObservedLatestInvoiceReported { get; set; }

    /// <summary>Gets or sets the observed latest invoice, which may predate the change.</summary>
    public string? ObservedLatestInvoiceReference { get; set; }
}
