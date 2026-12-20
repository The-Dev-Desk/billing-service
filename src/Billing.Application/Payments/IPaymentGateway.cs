namespace Billing.Application.Payments;

/// <summary>Provides payment-provider operations without granting billing access.</summary>
/// <remarks>Callers must authorize operations and durably coordinate operations that require replay and reconciliation.</remarks>
public interface IPaymentGateway
{
    /// <summary>Creates a provider customer for a billing account.</summary>
    /// <param name="billingAccountId">The local billing account identifier.</param>
    /// <param name="operationId">The durable identifier for this creation attempt.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider customer identifier.</returns>
    Task<string> CreateCustomerAsync(Guid billingAccountId, Guid operationId, CancellationToken cancellationToken);

    /// <summary>Creates a hosted recurring-subscription checkout session.</summary>
    /// <param name="request">The authorized, server-resolved checkout details.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hosted session.</returns>
    Task<HostedSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken);

    /// <summary>Creates a hosted payment-method update session.</summary>
    /// <param name="billingAccountId">The local billing account identifier.</param>
    /// <param name="operationId">The unique identifier for this portal creation attempt.</param>
    /// <param name="customerReference">The provider customer identifier resolved for the account.</param>
    /// <param name="portalConfigurationReference">The reviewed provider portal configuration identifier.</param>
    /// <param name="returnUrl">The trusted HTTPS URL to return to after the portal.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hosted session.</returns>
    Task<HostedSession> CreatePortalAsync(Guid billingAccountId, Guid operationId, string customerReference,
        string portalConfigurationReference, Uri returnUrl, CancellationToken cancellationToken);
}
