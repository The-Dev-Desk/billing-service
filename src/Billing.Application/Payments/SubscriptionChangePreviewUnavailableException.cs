namespace Billing.Application.Payments;

/// <summary>Indicates that the requested change cannot be safely previewed from the recorded Checkout state.</summary>
public sealed class SubscriptionChangePreviewUnavailableException : Exception
{
    /// <summary>Creates a non-sensitive preview-unavailable error.</summary>
    public SubscriptionChangePreviewUnavailableException() : base("The subscription change preview is unavailable.")
    {
    }
}
