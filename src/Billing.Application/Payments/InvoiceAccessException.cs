namespace Billing.Application.Payments;

/// <summary>Indicates that a provider invoice is missing or belongs to a different customer.</summary>
public sealed class InvoiceAccessException : Exception
{
    /// <summary>Creates an invoice access error without exposing provider details.</summary>
    public InvoiceAccessException() : base("The invoice is inaccessible.")
    {
    }
}
