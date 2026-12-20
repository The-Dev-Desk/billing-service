namespace Billing.Application.Features.BillingAccounts;

/// <summary>Persists payers and organization associations.</summary>
/// <remarks>Callers are responsible for authorization before mutations and before disclosing results.</remarks>
public interface IBillingAccountStore
{
    /// <summary>Finds or atomically creates the payer administered by an organization.</summary>
    /// <param name="organizationId">The authority organization.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The payer, or null if the organization is already linked to a different payer.</returns>
    Task<BillingAccount?> GetOrCreateForAuthorityAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Finds a payer by identifier.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The payer, or null if it does not exist.</returns>
    Task<BillingAccount?> FindAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Finds the payer linked to an organization without creating an association.</summary>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The payer, or null if the organization is not linked.</returns>
    Task<BillingAccount?> FindByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Checks whether an organization is linked to a payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the organization is linked to the payer.</returns>
    Task<bool> IsLinkedAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Reads one bounded page of a payer's linked organization identifiers.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="after">The previous page cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The page; callers must authorize before disclosing any identifiers or cursor.</returns>
    Task<BillingOrganizationPage> ListOrganizationsAsync(Guid accountId, Guid? after, CancellationToken cancellationToken);

    /// <summary>Atomically links an organization to a payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The link outcome.</returns>
    Task<OrganizationLinkResult> LinkAsync(Guid accountId, Guid organizationId, CancellationToken cancellationToken);
}
