namespace Billing.Application.Features.BillingAccounts;

/// <summary>Indicates that a billing account operation is inaccessible to the caller.</summary>
public sealed class BillingAccountAccessException : Exception
{
    /// <summary>Creates a non-disclosing access error.</summary>
    public BillingAccountAccessException() : base("The billing account operation is inaccessible.")
    {
    }
}
