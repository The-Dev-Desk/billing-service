namespace Billing.Application.Payments;

/// <summary>Contains trusted settings for a hosted payment-method update flow.</summary>
public sealed class PaymentMethodPortalSettings : PortalConfigurationSettings
{
    /// <summary>Creates settings for an explicitly reviewed Stripe portal configuration.</summary>
    /// <param name="configurationReference">The Stripe portal configuration identifier.</param>
    /// <param name="returnUrl">The trusted HTTPS return URL.</param>
    /// <exception cref="ArgumentException">The configuration reference or return URL is invalid.</exception>
    public PaymentMethodPortalSettings(string configurationReference, Uri returnUrl) : base(configurationReference, returnUrl)
    {
    }
}
