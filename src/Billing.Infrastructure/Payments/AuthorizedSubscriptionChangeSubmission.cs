using Billing.Application.Payments;
using Billing.Domain.Subscriptions;

namespace Billing.Infrastructure.Payments;

/// <summary>Prepares or retries a fenced subscription change after current payer and organization checks.</summary>
/// <remarks>This service is not registered or exposed. Provider state can change after preflight, and it does not reconcile
/// application, payment, revocation, or release the subscription fence.</remarks>
internal sealed class AuthorizedSubscriptionChangeSubmission
{
    private readonly BillingCustomerAccess customers;
    private readonly SubscriptionChangePreparationService preparation;
    private readonly SubscriptionChangeStatusService statuses;
    private readonly ISubscriptionChangeJournal journal;
    private readonly SubscriptionChangeSubmissionCoordinator coordinator;

    /// <summary>Creates an authorized submission service.</summary>
    /// <param name="customers">The payer-authorized customer resolver.</param>
    /// <param name="preparation">The current proposal and provider preflight.</param>
    /// <param name="statuses">The current authorization verifier for stored requests.</param>
    /// <param name="journal">The durable change journal.</param>
    /// <param name="coordinator">The fenced submission coordinator.</param>
    internal AuthorizedSubscriptionChangeSubmission(BillingCustomerAccess customers, SubscriptionChangePreparationService preparation,
        SubscriptionChangeStatusService statuses, ISubscriptionChangeJournal journal, SubscriptionChangeSubmissionCoordinator coordinator)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.preparation = preparation ?? throw new ArgumentNullException(nameof(preparation));
        this.statuses = statuses ?? throw new ArgumentNullException(nameof(statuses));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>Submits an authorized change or retries the exact saved request under its original operation identifier.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="operationId">The stable caller operation identifier.</param>
    /// <param name="purchases">The complete proposed organization purchases.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The unresolved journal state, or null when the recorded Checkout is unavailable.</returns>
    internal async Task<SubscriptionChangeClaimStatus?> SubmitAsync(Guid accountId, string sessionReference, Guid operationId,
        IEnumerable<ModulePurchase> purchases, string accessToken, CancellationToken cancellationToken)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_") || operationId == Guid.Empty)
            throw new ArgumentException("A valid Checkout session and operation identifier are required.");
        var draft = new CheckoutDraft(accountId, purchases);
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var existing = await journal.FindAsync(accountId, operationId, cancellationToken);
        if (existing is not null)
        {
            var status = await statuses.FindAuthorizedAsync(accountId, sessionReference, operationId, accessToken, cancellationToken);
            if (status is null)
                return null;
            var request = SubscriptionChangeJournalRequest.Restore(existing);
            if (!string.Equals(request.SessionReference, sessionReference, StringComparison.Ordinal) ||
                !string.Equals(request.Provider.CustomerReference, customer, StringComparison.Ordinal) ||
                !string.Equals(request.Provider.SubscriptionReference, status.SubscriptionReference, StringComparison.Ordinal) ||
                !SamePurchases(status.ProposedItems, request.Purchases))
                throw new InvalidDataException("The subscription change has a conflicting Checkout association.");
            if (!SamePurchases(draft.Items, request.Purchases))
                return SubscriptionChangeClaimStatus.Conflict;
            return await coordinator.SubmitAsync(request, cancellationToken);
        }

        var authorized = await preparation.AuthorizeAsync(accountId, sessionReference, draft.Items, accessToken, cancellationToken);
        if (authorized is null)
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var plan = await preparation.PrepareAsync(authorized, timeout.Token);
        var refreshed = await preparation.AuthorizeAsync(accountId, sessionReference, draft.Items, accessToken, cancellationToken);
        if (refreshed is null)
            return null;
        if (!SameBasis(authorized, refreshed))
            throw new InvalidDataException("The subscription change basis changed during provider preflight.");
        var newRequest = SubscriptionChangeJournalRequest.Create(plan, operationId);
        return await coordinator.SubmitAsync(newRequest, cancellationToken);
    }

    private static bool SameBasis(AuthorizedSubscriptionChange left, AuthorizedSubscriptionChange right) =>
        string.Equals(left.CustomerReference, right.CustomerReference, StringComparison.Ordinal) &&
        string.Equals(left.Basis.Completion.SubscriptionReference, right.Basis.Completion.SubscriptionReference, StringComparison.Ordinal) &&
        left.Basis.Completion.Proposal.OperationId == right.Basis.Completion.Proposal.OperationId &&
        SamePurchases(left.Basis.Completion.Proposal.Items, right.Basis.Completion.Proposal.Items) &&
        left.Basis.OriginalLines.OrderBy(item => item.PriceReference, StringComparer.Ordinal)
            .SequenceEqual(right.Basis.OriginalLines.OrderBy(item => item.PriceReference, StringComparer.Ordinal)) &&
        left.Allocations.Select(item => (item.Purchase.OrganizationId, item.Purchase.ModuleCode, item.Purchase.Seats, item.PriceReference))
            .SequenceEqual(right.Allocations.Select(item => (item.Purchase.OrganizationId, item.Purchase.ModuleCode, item.Purchase.Seats, item.PriceReference)));

    private static bool SamePurchases(IReadOnlyList<ModulePurchase> left, IReadOnlyList<ModulePurchase> right)
    {
        if (left.Count != right.Count)
            return false;
        var expected = left.ToDictionary(item => (item.OrganizationId, item.ModuleCode), item => item.Seats);
        return right.All(item => expected.TryGetValue((item.OrganizationId, item.ModuleCode), out var seats) && seats == item.Seats);
    }
}
