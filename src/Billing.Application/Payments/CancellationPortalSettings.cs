namespace Billing.Application.Payments;

/// <summary>Contains trusted settings for a hosted subscription cancellation flow.</summary>
public sealed class CancellationPortalSettings : PortalConfigurationSettings
{
    /// <summary>Creates settings for an explicitly reviewed cancellation portal configuration.</summary>
    /// <param name="configurationReference">The Stripe portal configuration identifier.</param>
    /// <param name="returnUrl">The trusted HTTPS return URL.</param>
    /// <exception cref="ArgumentException">The configuration reference or return URL is invalid.</exception>
    public CancellationPortalSettings(string configurationReference, Uri returnUrl) : base(configurationReference, returnUrl)
    {
    }
}
