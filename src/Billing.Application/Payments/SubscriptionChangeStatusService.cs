namespace Billing.Application.Payments;

/// <summary>Reads a journaled change only after verifying payer and organization authority.</summary>
/// <remarks>A response is not proof of payment, application, or entitlement.</remarks>
public sealed class SubscriptionChangeStatusService
{
    private readonly BillingCustomerAccess customers;
    private readonly CheckoutProposalService proposals;
    private readonly ICheckoutCompletionReader completions;
    private readonly ISubscriptionChangeStatusReader changes;
    private readonly ISubscriptionChangeInvoiceEventReader events;
    private readonly ISubscriptionChangeInvoiceSource invoices;

    /// <summary>Creates a change status query service.</summary>
    /// <param name="customers">The authorized journaled customer resolver.</param>
    /// <param name="proposals">The organization authority verifier.</param>
    /// <param name="completions">The recorded Checkout completion reader.</param>
    /// <param name="changes">The payer-scoped change reader.</param>
    /// <param name="events">The verified invoice-event correlation reader.</param>
    /// <param name="invoices">The owned provider invoice reader.</param>
    public SubscriptionChangeStatusService(BillingCustomerAccess customers, CheckoutProposalService proposals,
        ICheckoutCompletionReader completions, ISubscriptionChangeStatusReader changes, ISubscriptionChangeInvoiceEventReader events,
        ISubscriptionChangeInvoiceSource invoices)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.completions = completions ?? throw new ArgumentNullException(nameof(completions));
        this.changes = changes ?? throw new ArgumentNullException(nameof(changes));
        this.events = events ?? throw new ArgumentNullException(nameof(events));
        this.invoices = invoices ?? throw new ArgumentNullException(nameof(invoices));
    }

    /// <summary>Reads a payer-scoped change attempt for its recorded Checkout association.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded test-mode Checkout session.</param>
    /// <param name="operationId">The stable change operation identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized status, or null when the operation or association is not recorded.</returns>
    public async Task<SubscriptionChangeStatus?> GetAsync(Guid accountId, string sessionReference, Guid operationId, string accessToken,
        CancellationToken cancellationToken)
    {
        var change = await FindAuthorizedAsync(accountId, sessionReference, operationId, accessToken, cancellationToken);
        if (change is null)
            return null;
        var observed = await events.FindAsync(accountId, operationId, change.CustomerReference, change.SubscriptionReference, cancellationToken);
        ValidateCorrelations(observed);
        SubscriptionChangeInvoice? invoice = null;
        if (observed.Count == 1)
        {
            var reference = observed[0];
            invoice = await invoices.GetAsync(change.CustomerReference, change.SubscriptionReference, reference, cancellationToken);
            var refreshed = await FindAuthorizedAsync(accountId, sessionReference, operationId, accessToken, cancellationToken);
            if (refreshed is null)
                return null;
            if (!string.Equals(refreshed.CustomerReference, change.CustomerReference, StringComparison.Ordinal) ||
                !string.Equals(refreshed.SubscriptionReference, change.SubscriptionReference, StringComparison.Ordinal) ||
                !refreshed.ProposedItems.Select(item => (item.OrganizationId, item.ModuleCode, item.Seats))
                    .SequenceEqual(change.ProposedItems.Select(item => (item.OrganizationId, item.ModuleCode, item.Seats))))
                throw new InvalidDataException("The subscription change changed during invoice retrieval.");
            change = refreshed;
            observed = await events.FindAsync(accountId, operationId, change.CustomerReference, change.SubscriptionReference, cancellationToken);
            ValidateCorrelations(observed);
            if (observed.Count != 1 || !string.Equals(observed[0], reference, StringComparison.Ordinal))
                invoice = null;
        }
        return new SubscriptionChangeStatus(operationId, sessionReference, change.SubscriptionReference, change.ProposedItems,
            change.CreatedAt, change.SubmittedAt, change.Acknowledgement?.HasPendingUpdate, change.Acknowledgement?.PendingUpdateExpiresAt,
            change.Acknowledgement?.PendingMarkerMatches, observed.Count, invoice);
    }

    private static void ValidateCorrelations(IReadOnlyList<string> references)
    {
        if (references.Count > 2 || references.Any(reference => reference is null || !InvoiceQueryService.IsValidCursor(reference)))
            throw new InvalidDataException("The subscription change invoice correlations are invalid.");
    }

    /// <summary>Reads internal status data after validating the Checkout association and both organization allocations.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded test-mode Checkout session.</param>
    /// <param name="operationId">The stable change operation identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized internal data, or null when the operation or association is not recorded.</returns>
    internal async Task<SubscriptionChangeStatusData?> FindAuthorizedAsync(Guid accountId, string sessionReference, Guid operationId, string accessToken,
        CancellationToken cancellationToken)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_") || operationId == Guid.Empty)
            throw new ArgumentException("A valid Checkout session and operation identifier are required.");
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var completion = await completions.FindAsync(accountId, customer, sessionReference, cancellationToken);
        if (completion is null)
            return null;
        await proposals.EnsureAuthorizedAsync(accountId, completion.Proposal, accessToken, cancellationToken);
        var change = await changes.FindAsync(accountId, operationId, cancellationToken);
        if (change is null || !string.Equals(change.SessionReference, sessionReference, StringComparison.Ordinal))
            return null;
        if (change.OperationId != operationId || !string.Equals(change.CustomerReference, customer, StringComparison.Ordinal) ||
            !string.Equals(change.SubscriptionReference, completion.SubscriptionReference, StringComparison.Ordinal))
            throw new InvalidDataException("The subscription change has a conflicting Checkout association.");
        await proposals.EnsureAuthorizedAsync(accountId, change.ProposedItems, accessToken, cancellationToken);
        return change;
    }
}
