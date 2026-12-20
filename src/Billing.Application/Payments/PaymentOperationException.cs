namespace Billing.Application.Payments;

/// <summary>Indicates that a provider operation cannot safely proceed.</summary>
public sealed class PaymentOperationException : Exception
{
    /// <summary>Creates an operation error for the specified journal state.</summary>
    /// <param name="status">The state that prevented the operation.</param>
    public PaymentOperationException(ExternalOperationClaimStatus status) : base($"The payment operation cannot proceed: {status}.")
    {
        Status = status;
    }

    /// <summary>Gets the journal state that prevented the operation.</summary>
    public ExternalOperationClaimStatus Status { get; }
}
