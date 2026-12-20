namespace Billing.Infrastructure.Persistence;

/// <summary>Preserves a completed Checkout operation replaced after provider validation.</summary>
internal sealed class RetiredCheckoutRecord
{
    /// <summary>Gets or sets the payer identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the original stable operation identifier.</summary>
    public Guid OperationId { get; set; }

    /// <summary>Gets or sets the canonical server-resolved request.</summary>
    public string RequestData { get; set; } = string.Empty;

    /// <summary>Gets or sets when the operation was first recorded.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets the original provider session identifier.</summary>
    public string SessionReference { get; set; } = string.Empty;

    /// <summary>Gets or sets when the operation was replaced.</summary>
    public DateTimeOffset RetiredAt { get; set; }
}
