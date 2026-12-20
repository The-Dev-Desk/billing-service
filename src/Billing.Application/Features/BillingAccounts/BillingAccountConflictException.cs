namespace Billing.Application.Features.BillingAccounts;

/// <summary>Indicates that an organization already belongs to a different payer.</summary>
public sealed class BillingAccountConflictException : Exception
{
    /// <summary>Creates an organization association conflict.</summary>
    public BillingAccountConflictException() : base("The organization is already linked to another billing account.")
    {
    }
}
