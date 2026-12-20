using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Creates a restricted hosted subscription cancellation session for an authorized payer owner.</summary>
/// <remarks>The session affects the entire subscription, potentially including multiple organizations and modules.</remarks>
public sealed class CancellationPortalService
{
    private readonly BillingCustomerAccess customers;
    private readonly ISubscriptionCancellationGateway gateway;
    private readonly CancellationPortalSettings settings;

    /// <summary>Creates the cancellation portal coordinator.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="gateway">The provider cancellation portal adapter.</param>
    /// <param name="settings">The server-controlled cancellation portal settings.</param>
    public CancellationPortalService(BillingCustomerAccess customers, ISubscriptionCancellationGateway gateway, CancellationPortalSettings settings)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>Creates a cancellation session for a subscription belonging to the authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="subscriptionReference">The provider subscription identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The restricted hosted session.</returns>
    /// <exception cref="ArgumentException">The subscription identifier is invalid.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    /// <exception cref="SubscriptionAccessException">The subscription is inaccessible.</exception>
    public async Task<HostedSession> CreateAsync(Guid accountId, string subscriptionReference, string accessToken, CancellationToken cancellationToken)
    {
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(subscriptionReference));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await gateway.CreateAsync(accountId, Guid.NewGuid(), customer, subscriptionReference,
            settings.ConfigurationReference, settings.ReturnUrl, cancellationToken);
    }
}
