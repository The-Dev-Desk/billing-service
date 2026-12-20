namespace Billing.Application.Authorization;

/// <summary>Checks an authenticated user's authority over an organization.</summary>
public interface IOrganizationBillingAuthorizer
{
    /// <summary>Checks current organization ownership and Identity's tenant access policy.</summary>
    /// <param name="organizationId">The organization to authorize.</param>
    /// <param name="accessToken">The caller's validated bearer access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether Identity confirms the user is an accessible organization owner.</returns>
    /// <remarks>Callers must validate the token independently and authorize access to the billing account separately.</remarks>
    Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken);
}
