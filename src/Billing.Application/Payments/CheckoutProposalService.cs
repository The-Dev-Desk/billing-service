using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Reads proposed Checkout allocations only after checking current organization authority.</summary>
public sealed class CheckoutProposalService
{
    private readonly BillingAccountService accounts;
    private readonly IBillingAccountStore store;
    private readonly IOrganizationBillingAuthorizer authorizer;
    private readonly ICheckoutProposalReader proposals;

    /// <summary>Creates a proposal query service.</summary>
    /// <param name="accounts">The payer authorization service.</param>
    /// <param name="store">The organization link store.</param>
    /// <param name="authorizer">The current organization-authority verifier.</param>
    /// <param name="proposals">The journaled proposal reader.</param>
    public CheckoutProposalService(BillingAccountService accounts, IBillingAccountStore store, IOrganizationBillingAuthorizer authorizer,
        ICheckoutProposalReader proposals)
    {
        this.accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
    }

    /// <summary>Reads a proposed allocation if the caller currently owns the payer and every selected organization.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The proposal, or null when no operation exists.</returns>
    /// <exception cref="BillingAccountAccessException">The payer or an organization is inaccessible.</exception>
    public async Task<CheckoutProposal?> GetAsync(Guid accountId, string accessToken, CancellationToken cancellationToken)
    {
        var account = await accounts.GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        var proposal = await proposals.FindAsync(accountId, cancellationToken);
        if (proposal is null)
            return null;
        await EnsureOrganizationsAuthorizedAsync(account, proposal.Items, accessToken, cancellationToken);
        return proposal;
    }

    /// <summary>Checks current payer and organization authority for a stored proposal.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="proposal">The validated proposal.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    internal async Task EnsureAuthorizedAsync(Guid accountId, CheckoutProposal proposal, string accessToken, CancellationToken cancellationToken)
    {
        var account = await accounts.GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        await EnsureOrganizationsAuthorizedAsync(account, proposal.Items, accessToken, cancellationToken);
    }

    /// <summary>Checks current payer and organization authority for proposed purchases.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="items">The proposed organization purchases.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    internal async Task EnsureAuthorizedAsync(Guid accountId, IReadOnlyList<ModulePurchase> items, string accessToken, CancellationToken cancellationToken)
    {
        var account = await accounts.GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        await EnsureOrganizationsAuthorizedAsync(account, items, accessToken, cancellationToken);
    }

    private async Task EnsureOrganizationsAuthorizedAsync(BillingAccount account, IReadOnlyList<ModulePurchase> items, string accessToken,
        CancellationToken cancellationToken)
    {
        foreach (var organizationId in items.Select(item => item.OrganizationId).Distinct())
        {
            if (!await store.IsLinkedAsync(account.Id, organizationId, cancellationToken) ||
                (organizationId != account.AuthorityOrganizationId &&
                 !await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken)))
                throw new BillingAccountAccessException();
        }
    }
}
