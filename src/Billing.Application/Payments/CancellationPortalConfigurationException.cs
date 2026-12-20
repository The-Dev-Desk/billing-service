namespace Billing.Application.Payments;

/// <summary>Indicates that the provider cancellation portal configuration is unavailable or unsafe.</summary>
public sealed class CancellationPortalConfigurationException : Exception
{
    /// <summary>Creates a non-sensitive cancellation configuration error.</summary>
    public CancellationPortalConfigurationException() : base("The cancellation portal is unavailable or unsafe.")
    {
    }
}
