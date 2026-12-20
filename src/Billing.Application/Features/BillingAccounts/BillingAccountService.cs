using Billing.Application.Authorization;

namespace Billing.Application.Features.BillingAccounts;

/// <summary>Manages payer associations after checking current organization authority.</summary>
public sealed class BillingAccountService
{
    private readonly IOrganizationBillingAuthorizer authorizer;
    private readonly IBillingAccountStore store;

    /// <summary>Creates the payer association service.</summary>
    /// <param name="authorizer">The current organization-authority verifier.</param>
    /// <param name="store">The account persistence port.</param>
    public BillingAccountService(IOrganizationBillingAuthorizer authorizer, IBillingAccountStore store)
    {
        this.authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Creates or retrieves the payer administered by an organization owner.</summary>
    /// <param name="organizationId">The payer's authority organization.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The payer administered by the organization.</returns>
    /// <exception cref="BillingAccountAccessException">The caller lacks authority.</exception>
    /// <exception cref="BillingAccountConflictException">The organization belongs to another payer.</exception>
    public async Task<BillingAccount> GetOrCreateAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
    {
        if (!await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken))
            throw new BillingAccountAccessException();
        return await store.GetOrCreateForAuthorityAsync(organizationId, cancellationToken) ?? throw new BillingAccountConflictException();
    }

    /// <summary>Links an organization when the caller owns both it and the payer's authority organization.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="organizationId">The organization to associate.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the link was created or already existed.</returns>
    /// <exception cref="BillingAccountAccessException">The account is inaccessible or the caller lacks authority.</exception>
    /// <exception cref="BillingAccountConflictException">The organization belongs to another payer.</exception>
    public async Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, string accessToken, CancellationToken cancellationToken)
    {
        var account = await GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        if (organizationId != account.AuthorityOrganizationId &&
            !await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken))
            throw new BillingAccountAccessException();

        var result = await store.LinkAsync(accountId, organizationId, cancellationToken);
        if (result == OrganizationLinkResult.LinkedElsewhere)
            throw new BillingAccountConflictException();
        if (result is not (OrganizationLinkResult.Linked or OrganizationLinkResult.AlreadyLinked))
            throw new InvalidOperationException("Unknown organization link result.");
        return result;
    }

    /// <summary>Finds a payer only when the caller owns its authority organization.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized payer.</returns>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    public async Task<BillingAccount> GetAuthorizedAsync(Guid accountId, string accessToken, CancellationToken cancellationToken)
    {
        var account = await store.FindAsync(accountId, cancellationToken);
        if (account is null || !await authorizer.IsOwnerWithTenantAccessAsync(account.AuthorityOrganizationId, accessToken, cancellationToken))
            throw new BillingAccountAccessException();
        return account;
    }

    /// <summary>Finds an organization's payer only when the caller owns both the organization and payer authority.</summary>
    /// <param name="organizationId">The linked organization identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized payer, or null if the organization is not linked.</returns>
    /// <exception cref="BillingAccountAccessException">The caller lacks current ownership of either organization.</exception>
    public async Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("An organization identifier is required.", nameof(organizationId));
        if (!await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken))
            throw new BillingAccountAccessException();
        var account = await store.FindByOrganizationAsync(organizationId, cancellationToken);
        if (account is not null && account.AuthorityOrganizationId != organizationId &&
            !await authorizer.IsOwnerWithTenantAccessAsync(account.AuthorityOrganizationId, accessToken, cancellationToken))
            throw new BillingAccountAccessException();
        return account;
    }

    /// <summary>Reads a page of linked organizations only when the caller owns the payer and every returned organization.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="after">The previous page cursor, or null for the first page.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized page of organization identifiers.</returns>
    /// <exception cref="BillingAccountAccessException">The payer or an organization in the page is inaccessible.</exception>
    public async Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, string accessToken, CancellationToken cancellationToken)
    {
        if (after == Guid.Empty)
            throw new ArgumentException("The organization cursor cannot be empty.", nameof(after));
        var account = await GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        var page = await store.ListOrganizationsAsync(accountId, after, cancellationToken);
        foreach (var organizationId in page.OrganizationIds)
        {
            if (organizationId != account.AuthorityOrganizationId &&
                !await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken))
                throw new BillingAccountAccessException();
        }
        return page;
    }
}
