using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Resolves a journaled provider customer only after verifying payer authority.</summary>
public sealed class BillingCustomerAccess
{
    private readonly BillingAccountService accounts;
    private readonly IExternalOperationJournal journal;

    /// <summary>Creates a customer access verifier.</summary>
    /// <param name="accounts">The payer authorization service.</param>
    /// <param name="journal">The customer operation journal.</param>
    public BillingCustomerAccess(BillingAccountService accounts, IExternalOperationJournal journal)
    {
        this.accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
    }

    /// <summary>Resolves the completed provider customer for an authorized payer owner.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded provider customer identifier.</returns>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<string> GetAsync(Guid accountId, string accessToken, CancellationToken cancellationToken)
    {
        await accounts.GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        return await journal.FindCompletedCustomerAsync(accountId, cancellationToken) ?? throw new CustomerNotReadyException();
    }
}
