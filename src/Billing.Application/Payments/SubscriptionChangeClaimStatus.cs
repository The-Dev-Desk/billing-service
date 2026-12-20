namespace Billing.Application.Payments;

/// <summary>Describes the durable state of a proposed subscription change submission.</summary>
public enum SubscriptionChangeClaimStatus
{
    /// <summary>The caller owns the submission lease.</summary>
    Acquired,

    /// <summary>Another caller currently owns the submission lease.</summary>
    Busy,

    /// <summary>A provider response was recorded; the subscription still requires reconciliation.</summary>
    Submitted,

    /// <summary>The operation or subscription conflicts with a previously recorded request.</summary>
    Conflict,

    /// <summary>The uncertain operation is too old for an automatic provider retry.</summary>
    NeedsReconciliation
}
