using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads the recorded Checkout session after checking current payer authority.</summary>
public sealed class CheckoutStatusService
{
    private readonly BillingCustomerAccess customers;
    private readonly ICheckoutSessionLookup sessions;
    private readonly ICheckoutStatusSource provider;

    /// <summary>Creates a Checkout status query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="sessions">The recorded Checkout session lookup.</param>
    /// <param name="provider">The provider Checkout status source.</param>
    public CheckoutStatusService(BillingCustomerAccess customers, ICheckoutSessionLookup sessions, ICheckoutStatusSource provider)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>Reads the current status of the payer's recorded Checkout session.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The session status, or null when no session has been recorded.</returns>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<CheckoutSessionStatus?> GetAsync(Guid accountId, string accessToken, CancellationToken cancellationToken)
    {
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var reference = await sessions.FindCompletedSessionAsync(accountId, cancellationToken);
        return reference is null ? null : await provider.GetAsync(reference, customer, cancellationToken);
    }
}
