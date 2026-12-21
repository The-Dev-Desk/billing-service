namespace Billing.Application.Authorization;

/// <summary>Reads the authenticated user's current Identity organization membership.</summary>
public interface ICurrentOrganizationMembershipReader
{
    /// <summary>Finds an active user and membership in an active organization.</summary>
    /// <remarks>The result is point-in-time and is not an entitlement or a reservation.</remarks>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The observed membership, or null when Identity denies access.</returns>
    Task<CurrentOrganizationMembership?> FindAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken);
}
