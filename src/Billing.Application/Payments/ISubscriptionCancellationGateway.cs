namespace Billing.Application.Payments;

/// <summary>Creates a restricted provider-hosted cancellation session.</summary>
public interface ISubscriptionCancellationGateway
{
    /// <summary>Checks subscription ownership and creates a cancellation deep link.</summary>
    /// <param name="accountId">The local billing account identifier.</param>
    /// <param name="operationId">The unique identifier for this portal creation attempt.</param>
    /// <param name="customerReference">The payer's recorded provider customer.</param>
    /// <param name="subscriptionReference">The subscription to cancel.</param>
    /// <param name="configurationReference">The reviewed provider portal configuration.</param>
    /// <param name="returnUrl">The trusted HTTPS return URL.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The restricted hosted session.</returns>
    Task<HostedSession> CreateAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
        string configurationReference, Uri returnUrl, CancellationToken cancellationToken);
}
