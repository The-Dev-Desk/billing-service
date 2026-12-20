namespace Billing.Infrastructure.Persistence;

/// <summary>Associates a completed Checkout session with its original proposal and subscription, without granting access.</summary>
internal sealed class CheckoutCompletionRecord
{
    /// <summary>Gets or sets the provider Checkout session identifier.</summary>
    public string SessionReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the verified customer identifier.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the provider subscription identifier.</summary>
    public string SubscriptionReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the original Checkout operation identifier.</summary>
    public Guid OperationId { get; set; }

    /// <summary>Gets or sets the original canonical proposal; it is not an entitlement.</summary>
    public string RequestData { get; set; } = string.Empty;

    /// <summary>Gets or sets the last observed Checkout payment status, or null for an older record.</summary>
    public string? PaymentStatus { get; set; }

    /// <summary>Gets or sets when the provider state was last verified.</summary>
    public DateTimeOffset RefreshedAt { get; set; }

    /// <summary>Gets or sets the verified event used for the association.</summary>
    public string LastEventReference { get; set; } = string.Empty;
}
