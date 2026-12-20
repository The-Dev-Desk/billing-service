namespace Billing.Application.Payments;

/// <summary>Retrieves authoritative current subscription state from a payment provider.</summary>
public interface ISubscriptionStateSource
{
    /// <summary>Retrieves the provider's current state for a subscription.</summary>
    /// <param name="reference">The provider subscription identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current state, which is not an entitlement decision.</returns>
    Task<ProviderSubscriptionState> GetAsync(string reference, CancellationToken cancellationToken);
}
