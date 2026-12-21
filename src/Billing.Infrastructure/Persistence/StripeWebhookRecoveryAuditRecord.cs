namespace Billing.Infrastructure.Persistence;

/// <summary>Records a manual webhook recovery action without storing the event payload.</summary>
internal sealed class StripeWebhookRecoveryAuditRecord
{
    /// <summary>Gets or sets the database-generated audit identifier.</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets the recovered Stripe event identifier.</summary>
    public string EventReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the event type.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>Gets or sets the affected reconciliation projection.</summary>
    public string Projection { get; set; } = string.Empty;

    /// <summary>Gets or sets the number of failed attempts before recovery.</summary>
    public int PreviousAttemptCount { get; set; }

    /// <summary>Gets or sets the last recorded failure category, if any.</summary>
    public string? PreviousFailureCategory { get; set; }

    /// <summary>Gets or sets the operator-provided recovery reason.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Gets or sets the original database login.</summary>
    public string OriginalLogin { get; set; } = string.Empty;

    /// <summary>Gets or sets the current database principal.</summary>
    public string DatabasePrincipal { get; set; } = string.Empty;

    /// <summary>Gets or sets when the recovery was recorded.</summary>
    public DateTimeOffset RecoveredAt { get; set; }
}
