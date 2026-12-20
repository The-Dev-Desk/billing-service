namespace Billing.Application.Payments;

/// <summary>Retrieves current provider dispute state for reconciliation.</summary>
public interface IDisputeStateSource
{
    /// <summary>Retrieves the dispute and its verified charge customer association.</summary>
    /// <param name="reference">The provider dispute identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current provider dispute state.</returns>
    Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken);
}
