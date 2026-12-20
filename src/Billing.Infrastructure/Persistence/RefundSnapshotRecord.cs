namespace Billing.Infrastructure.Persistence;

/// <summary>Persists the latest reconciled provider refund without granting access.</summary>
internal sealed class RefundSnapshotRecord
{
    /// <summary>Gets or sets the provider refund identifier.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the customer on the refunded charge.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the refunded charge identifier.</summary>
    public string ChargeReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the associated payment intent identifier, when present.</summary>
    public string? PaymentIntentReference { get; set; }

    /// <summary>Gets or sets the provider refund status.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider currency code.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Gets or sets the refund amount in the smallest currency unit.</summary>
    public long Amount { get; set; }

    /// <summary>Gets or sets when the provider created the refund.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the provider state was refreshed.</summary>
    public DateTimeOffset RefreshedAt { get; set; }

    /// <summary>Gets or sets the verified event that triggered the refresh.</summary>
    public string LastEventReference { get; set; } = string.Empty;
}
