using Billing.Application.Payments;

namespace Billing.Infrastructure.Payments;

/// <summary>Fences an exact provider submission without resolving its outcome.</summary>
/// <remarks>This internal coordinator is not registered or exposed. Callers must separately authorize the payer and all
/// organizations, validate current provider state, and reconcile every outcome before granting access or submitting another change.</remarks>
internal sealed class SubscriptionChangeSubmissionCoordinator
{
    private readonly ICheckoutCompletionReader completions;
    private readonly ISubscriptionChangeJournal journal;
    private readonly ISubscriptionChangeSubmitter submitter;

    /// <summary>Creates a fenced submission coordinator.</summary>
    /// <param name="completions">The recorded Checkout association reader.</param>
    /// <param name="journal">The durable submission journal.</param>
    /// <param name="submitter">The provider submission adapter.</param>
    internal SubscriptionChangeSubmissionCoordinator(ICheckoutCompletionReader completions, ISubscriptionChangeJournal journal,
        ISubscriptionChangeSubmitter submitter)
    {
        this.completions = completions ?? throw new ArgumentNullException(nameof(completions));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.submitter = submitter ?? throw new ArgumentNullException(nameof(submitter));
    }

    /// <summary>Claims and submits the exact request, retaining uncertainty on failure.</summary>
    /// <param name="request">The canonical provider request and organization allocation.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The claim state, or Submitted when the response was durably recorded. Submitted is not proof of application or payment.</returns>
    /// <exception cref="InvalidDataException">The recorded Checkout association conflicts with the request.</exception>
    /// <exception cref="InvalidOperationException">The journal returned an invalid claim or the response could not be fenced.</exception>
    internal async Task<SubscriptionChangeClaimStatus> SubmitAsync(SubscriptionChangeJournalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var provider = request.Provider;
        var completion = await completions.FindAsync(provider.AccountId, provider.CustomerReference, request.SessionReference, cancellationToken);
        if (completion is null || !string.Equals(completion.SubscriptionReference, provider.SubscriptionReference, StringComparison.Ordinal))
            throw new InvalidDataException("The subscription change has a conflicting Checkout association.");

        var claim = await journal.ClaimAsync(provider.AccountId, provider.SubscriptionReference, provider.OperationId, request.CanonicalData,
            cancellationToken);
        if (claim.Status != SubscriptionChangeClaimStatus.Acquired)
        {
            if (claim.LeaseId is not null || claim.Status is not (SubscriptionChangeClaimStatus.Busy or SubscriptionChangeClaimStatus.Submitted or
                SubscriptionChangeClaimStatus.Conflict or SubscriptionChangeClaimStatus.NeedsReconciliation))
                throw new InvalidOperationException("The subscription change journal returned an invalid claim.");
            return claim.Status;
        }
        if (claim.LeaseId is not { } leaseId || leaseId == Guid.Empty)
            throw new InvalidOperationException("The subscription change journal returned an invalid lease.");

        var acknowledgement = await submitter.SubmitAsync(provider, cancellationToken);
        if (!await journal.MarkSubmittedAsync(provider.AccountId, provider.OperationId, leaseId, acknowledgement, cancellationToken))
            throw new InvalidOperationException("The subscription change response could not be recorded under its lease; reconciliation is required.");
        return SubscriptionChangeClaimStatus.Submitted;
    }
}
