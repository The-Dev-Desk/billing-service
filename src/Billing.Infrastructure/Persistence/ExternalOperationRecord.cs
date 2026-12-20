namespace Billing.Infrastructure.Persistence;

/// <summary>Persists one recoverable provider operation for a payer.</summary>
internal sealed class ExternalOperationRecord
{
    /// <summary>Gets or sets the payer identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the provider operation kind.</summary>
    public int Kind { get; set; }

    /// <summary>Gets or sets the stable operation identifier.</summary>
    public Guid OperationId { get; set; }

    /// <summary>Gets or sets canonical, server-resolved operation parameters.</summary>
    public string RequestData { get; set; } = string.Empty;

    /// <summary>Gets or sets when the operation was first recorded.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets the current fencing identifier.</summary>
    public Guid? LeaseId { get; set; }

    /// <summary>Gets or sets when another caller may reclaim the lease.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>Gets or sets the provider result identifier after completion.</summary>
    public string? ResultReference { get; set; }

    /// <summary>Gets or sets the hosted session URL after checkout completion.</summary>
    public string? ResultUrl { get; set; }
}
