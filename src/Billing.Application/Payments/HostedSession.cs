namespace Billing.Application.Payments;

/// <summary>Identifies a provider-hosted session.</summary>
/// <param name="Reference">The provider's session identifier.</param>
/// <param name="Url">The HTTPS URL to which the authorized customer can be redirected.</param>
public sealed record HostedSession(string Reference, Uri Url);
