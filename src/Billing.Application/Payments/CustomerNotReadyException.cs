namespace Billing.Application.Payments;

/// <summary>Indicates that a payer does not yet have a completed provider customer.</summary>
public sealed class CustomerNotReadyException : Exception
{
    /// <summary>Creates a customer-not-ready error.</summary>
    public CustomerNotReadyException() : base("The payer does not have a completed provider customer.")
    {
    }
}
