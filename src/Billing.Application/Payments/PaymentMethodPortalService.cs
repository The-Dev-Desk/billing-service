namespace Billing.Application.Payments;

/// <summary>Creates a restricted hosted payment-method update session for an authorized payer owner.</summary>
/// <remarks>Each request creates a new ephemeral session; issuance is not a payment or subscription change.</remarks>
public sealed class PaymentMethodPortalService
{
    private readonly BillingCustomerAccess customers;
    private readonly IPaymentGateway gateway;
    private readonly PaymentMethodPortalSettings settings;

    /// <summary>Creates the payment-method portal coordinator.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="gateway">The payment provider adapter.</param>
    /// <param name="settings">The server-controlled portal settings.</param>
    public PaymentMethodPortalService(BillingCustomerAccess customers, IPaymentGateway gateway, PaymentMethodPortalSettings settings)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>Creates a new payment-method update session for the payer's recorded customer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The restricted hosted session.</returns>
    /// <exception cref="Billing.Application.Features.BillingAccounts.BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<HostedSession> CreateAsync(Guid accountId, string accessToken, CancellationToken cancellationToken)
    {
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await gateway.CreatePortalAsync(accountId, Guid.NewGuid(), customer, settings.ConfigurationReference,
            settings.ReturnUrl, cancellationToken);
    }
}
