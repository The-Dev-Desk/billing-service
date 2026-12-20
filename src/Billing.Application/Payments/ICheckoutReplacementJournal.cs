namespace Billing.Application.Payments;

/// <summary>Atomically replaces a recorded Checkout operation while retaining its history.</summary>
public interface ICheckoutReplacementJournal
{
    /// <summary>Claims a replacement or returns its existing durable state.</summary>
    /// <remarks>The caller must first verify that the previous provider session is safely replaceable.</remarks>
    /// <param name="accountId">The paying account.</param>
    /// <param name="previousReference">The expected previously recorded session identifier.</param>
    /// <param name="operationId">The new stable operation identifier.</param>
    /// <param name="requestData">The canonical server-resolved replacement parameters.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The claim or existing outcome.</returns>
    Task<ExternalOperationClaim> ClaimReplacementAsync(Guid accountId, string previousReference, Guid operationId, string requestData,
        CancellationToken cancellationToken);
}
