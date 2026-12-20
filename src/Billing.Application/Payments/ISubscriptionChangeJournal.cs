namespace Billing.Application.Payments;

/// <summary>Fences uncertain provider change submissions for a recorded Checkout subscription.</summary>
/// <remarks>Request data must contain no credentials, access tokens, or payment details. Submission is not application or payment.</remarks>
public interface ISubscriptionChangeJournal
{
    /// <summary>Reads a payer-scoped journal entry for internal recovery.</summary>
    /// <remarks>The caller must authorize access before exposing any information. The request data is sensitive.</remarks>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded entry, or null if no entry exists for the payer and operation.</returns>
    Task<SubscriptionChangeJournalEntry?> FindAsync(Guid accountId, Guid operationId, CancellationToken cancellationToken);

    /// <summary>Claims or inspects a durable change submission.</summary>
    /// <param name="accountId">The authorized payer identifier.</param>
    /// <param name="subscriptionReference">The recorded provider subscription identifier.</param>
    /// <param name="operationId">The stable caller operation identifier.</param>
    /// <param name="requestData">The canonical server-resolved operation parameters.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The claim status and fencing identifier if acquired.</returns>
    Task<SubscriptionChangeClaim> ClaimAsync(Guid accountId, string subscriptionReference, Guid operationId, string requestData,
        CancellationToken cancellationToken);

    /// <summary>Records that the current lease received a provider response; this does not establish that the change applied.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="leaseId">The acquired fencing identifier.</param>
    /// <param name="acknowledgement">The limited provider response observation, not proof of application or payment.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the current lease recorded the response.</returns>
    Task<bool> MarkSubmittedAsync(Guid accountId, Guid operationId, Guid leaseId, SubscriptionChangeAcknowledgement acknowledgement,
        CancellationToken cancellationToken);
}
