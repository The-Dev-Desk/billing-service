namespace Billing.Application.Payments;

/// <summary>Describes the result of attempting to claim a provider operation.</summary>
public enum ExternalOperationClaimStatus
{
    /// <summary>The caller owns the operation lease.</summary>
    Acquired,

    /// <summary>Another caller currently owns the operation lease.</summary>
    Busy,

    /// <summary>The provider result was previously recorded.</summary>
    Completed,

    /// <summary>The operation identifier or parameters conflict with an existing operation.</summary>
    Conflict,

    /// <summary>The uncertain operation is too old for an automatic provider retry.</summary>
    NeedsReconciliation
}
