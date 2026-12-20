namespace Billing.Infrastructure.Persistence;

/// <summary>Persists the latest reconciled provider payment intent without granting access.</summary>
internal sealed class PaymentIntentSnapshotRecord
{
    /// <summary>Gets or sets the provider payment intent identifier.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the provider customer identifier.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider payment intent status.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider currency code.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Gets or sets the intended amount in the smallest currency unit.</summary>
    public long Amount { get; set; }

    /// <summary>Gets or sets the received amount in the smallest currency unit.</summary>
    public long AmountReceived { get; set; }

    /// <summary>Gets or sets when the provider created the payment intent.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the provider state was refreshed.</summary>
    public DateTimeOffset RefreshedAt { get; set; }

    /// <summary>Gets or sets the verified event that triggered the refresh.</summary>
    public string LastEventReference { get; set; } = string.Empty;
}
