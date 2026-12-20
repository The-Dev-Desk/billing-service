namespace Billing.Application.Payments;

/// <summary>Retrieves current provider refund state for reconciliation.</summary>
public interface IRefundStateSource
{
    /// <summary>Retrieves the refund and its verified charge customer association.</summary>
    /// <param name="reference">The provider refund identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current provider refund state.</returns>
    Task<ProviderRefundState> GetAsync(string reference, CancellationToken cancellationToken);
}
