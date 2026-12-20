namespace Billing.Infrastructure.Persistence;

/// <summary>Persists the latest reconciled provider subscription state without granting access.</summary>
internal sealed class SubscriptionSnapshotRecord
{
    /// <summary>Gets or sets the provider subscription identifier.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the provider customer identifier.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider subscription status.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets whether cancellation is scheduled at the period end.</summary>
    public bool CancelAtPeriodEnd { get; set; }

    /// <summary>Gets or sets the scheduled cancellation time.</summary>
    public DateTime? CancelAt { get; set; }

    /// <summary>Gets or sets when cancellation was requested or performed.</summary>
    public DateTime? CanceledAt { get; set; }

    /// <summary>Gets or sets the trial end time.</summary>
    public DateTime? TrialEnd { get; set; }

    /// <summary>Gets or sets whether the provider reports a pending update, or null when unknown.</summary>
    public bool? HasPendingUpdate { get; set; }

    /// <summary>Gets or sets when the reported pending update expires.</summary>
    public DateTimeOffset? PendingUpdateExpiresAt { get; set; }

    /// <summary>Gets or sets when the provider state was refreshed.</summary>
    public DateTimeOffset RefreshedAt { get; set; }

    /// <summary>Gets or sets the verified event that triggered the refresh.</summary>
    public string LastEventReference { get; set; } = string.Empty;
}
