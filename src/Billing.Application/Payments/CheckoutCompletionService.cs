namespace Billing.Application.Payments;

/// <summary>Reads reconciled Checkout associations after checking current payer and organization authority.</summary>
public sealed class CheckoutCompletionService
{
    private readonly BillingCustomerAccess customers;
    private readonly CheckoutProposalService proposals;
    private readonly ICheckoutCompletionReader completions;

    /// <summary>Creates a Checkout completion query service.</summary>
    /// <param name="customers">The authorized journaled customer resolver.</param>
    /// <param name="proposals">The proposal authority verifier.</param>
    /// <param name="completions">The recorded completion reader.</param>
    public CheckoutCompletionService(BillingCustomerAccess customers, CheckoutProposalService proposals, ICheckoutCompletionReader completions)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.completions = completions ?? throw new ArgumentNullException(nameof(completions));
    }

    /// <summary>Reads a reconciled association without inferring payment, current quantities, or entitlements.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The test-mode Checkout session identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded association, or null if reconciliation has not recorded it.</returns>
    public async Task<CheckoutCompletion?> GetAsync(Guid accountId, string sessionReference, string accessToken, CancellationToken cancellationToken)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(sessionReference));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var completion = await completions.FindAsync(accountId, customer, sessionReference, cancellationToken);
        if (completion is not null)
            await proposals.EnsureAuthorizedAsync(accountId, completion.Proposal, accessToken, cancellationToken);
        return completion;
    }
}
