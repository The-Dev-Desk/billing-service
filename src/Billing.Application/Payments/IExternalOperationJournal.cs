namespace Billing.Application.Payments;

/// <summary>Coordinates recoverable provider operations for a payer.</summary>
/// <remarks>Request data must contain no credentials, access tokens, or payment details.</remarks>
public interface IExternalOperationJournal
{
    /// <summary>Finds the completed customer when the payer and journal agree.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The customer reference, or null if customer creation is not complete.</returns>
    Task<string?> FindCompletedCustomerAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Claims an operation or reports its durable state.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="kind">The operation kind.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="requestData">The canonical server-resolved operation parameters.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The claim or existing outcome.</returns>
    Task<ExternalOperationClaim> ClaimAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, string requestData,
        CancellationToken cancellationToken);

    /// <summary>Claims only the current Checkout operation; never inserts or replaces one.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The expected existing operation identifier.</param>
    /// <param name="requestData">The canonical server-resolved operation parameters.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The claim or conflict if the expected operation is not current.</returns>
    Task<ExternalOperationClaim> ClaimExistingCheckoutAsync(Guid accountId, Guid operationId, string requestData,
        CancellationToken cancellationToken);

    /// <summary>Releases a Checkout lease after a failure known to precede session creation.</summary>
    /// <remarks>Never call this after attempting to create a provider session, whose outcome may be uncertain.</remarks>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The stable Checkout operation identifier.</param>
    /// <param name="leaseId">The acquired fencing identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the current incomplete lease was released.</returns>
    Task<bool> ReleaseCheckoutBeforeProviderCallAsync(Guid accountId, Guid operationId, Guid leaseId, CancellationToken cancellationToken);

    /// <summary>Records a provider result only if the caller still owns the lease.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="kind">The operation kind.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="leaseId">The acquired fencing identifier.</param>
    /// <param name="resultReference">The provider object identifier.</param>
    /// <param name="resultUrl">The hosted URL for checkout, or null for a customer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the current lease recorded the result.</returns>
    Task<bool> CompleteAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, Guid leaseId,
        string resultReference, string? resultUrl, CancellationToken cancellationToken);
}
