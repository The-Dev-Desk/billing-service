namespace Billing.Application.Payments;

/// <summary>Contains trusted settings for a restricted hosted portal flow.</summary>
public abstract class PortalConfigurationSettings
{
    /// <summary>Creates settings for an explicitly reviewed Stripe portal configuration.</summary>
    /// <param name="configurationReference">The Stripe portal configuration identifier.</param>
    /// <param name="returnUrl">The trusted HTTPS return URL.</param>
    /// <exception cref="ArgumentException">The configuration reference or return URL is invalid.</exception>
    protected PortalConfigurationSettings(string configurationReference, Uri returnUrl)
    {
        if (string.IsNullOrWhiteSpace(configurationReference) || !ProviderCursor.IsValid(configurationReference, "bpc_"))
            throw new ArgumentException("A valid Stripe portal configuration reference is required.", nameof(configurationReference));
        if (returnUrl is null || !returnUrl.IsAbsoluteUri || returnUrl.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(returnUrl.UserInfo) || returnUrl.OriginalString.Length > 2048)
            throw new ArgumentException("A trusted absolute HTTPS return URL is required.", nameof(returnUrl));
        ConfigurationReference = configurationReference;
        ReturnUrl = returnUrl;
    }

    /// <summary>Gets the Stripe portal configuration identifier.</summary>
    public string ConfigurationReference { get; }

    /// <summary>Gets the trusted return URL.</summary>
    public Uri ReturnUrl { get; }
}
