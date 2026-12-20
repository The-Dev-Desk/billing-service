namespace Billing.Infrastructure.Persistence;

/// <summary>Persists the latest reconciled provider invoice without granting access.</summary>
internal sealed class InvoiceSnapshotRecord
{
    /// <summary>Gets or sets the provider invoice identifier.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the provider customer identifier.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the subscription identifier when supplied by the provider.</summary>
    public string? SubscriptionReference { get; set; }

    /// <summary>Gets or sets the provider invoice status.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider currency code.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Gets or sets the amount due in the smallest currency unit.</summary>
    public long AmountDue { get; set; }

    /// <summary>Gets or sets the amount paid in the smallest currency unit.</summary>
    public long AmountPaid { get; set; }

    /// <summary>Gets or sets when the provider created the invoice.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the provider state was refreshed.</summary>
    public DateTimeOffset RefreshedAt { get; set; }

    /// <summary>Gets or sets the verified event that triggered the refresh.</summary>
    public string LastEventReference { get; set; } = string.Empty;
}
