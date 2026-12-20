namespace Billing.Application.Payments;

/// <summary>Indicates that a subscription can no longer be canceled through the portal.</summary>
public sealed class SubscriptionCancellationUnavailableException : Exception
{
    /// <summary>Creates a non-sensitive cancellation state error.</summary>
    public SubscriptionCancellationUnavailableException() : base("The subscription cannot be canceled through the portal.")
    {
    }
}
