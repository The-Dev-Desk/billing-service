namespace Billing.Application.Payments;

/// <summary>Retrieves current provider invoice state for reconciliation.</summary>
public interface IInvoiceStateSource
{
    /// <summary>Retrieves one current provider invoice.</summary>
    /// <param name="reference">The provider invoice identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current provider invoice state.</returns>
    Task<ProviderInvoiceState> GetAsync(string reference, CancellationToken cancellationToken);
}
