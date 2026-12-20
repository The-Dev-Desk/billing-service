namespace Billing.Application.Payments;

/// <summary>Retrieves current provider payment intent state for reconciliation.</summary>
public interface IPaymentIntentStateSource
{
    /// <summary>Retrieves the current payment intent state.</summary>
    /// <param name="reference">The provider payment intent identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider payment intent and customer association.</returns>
    Task<ProviderPaymentIntentState> GetAsync(string reference, CancellationToken cancellationToken);
}
