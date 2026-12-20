namespace Billing.Application.Payments;

/// <summary>Verifies payment-provider webhook requests before ingestion.</summary>
public interface IWebhookVerifier
{
    /// <summary>Verifies the original payload and provider signature.</summary>
    /// <param name="payload">The original request body, without reserialization.</param>
    /// <param name="signature">The provider signature header.</param>
    /// <returns>The verified event envelope.</returns>
    VerifiedProviderEvent Verify(string payload, string signature);
}
