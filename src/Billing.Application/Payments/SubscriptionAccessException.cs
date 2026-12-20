namespace Billing.Application.Payments;

/// <summary>Indicates that a provider subscription is inaccessible to the payer.</summary>
public sealed class SubscriptionAccessException : Exception
{
    /// <summary>Creates a subscription access error.</summary>
    public SubscriptionAccessException() : base("The subscription is not accessible to the payer.")
    {
    }
}
