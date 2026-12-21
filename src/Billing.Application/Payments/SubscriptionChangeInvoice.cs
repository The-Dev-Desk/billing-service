namespace Billing.Application.Payments;

/// <summary>Describes a current provider invoice correlated with a subscription change.</summary>
/// <remarks>This observation does not establish that the change applied or grant access.</remarks>
/// <param name="Status">The provider invoice status.</param>
/// <param name="HostedUrl">The provider-hosted invoice URL when the invoice is open and the provider supplies one.</param>
public sealed record SubscriptionChangeInvoice(string Status, Uri? HostedUrl);
