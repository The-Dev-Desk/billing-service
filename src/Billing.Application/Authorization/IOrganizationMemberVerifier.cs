namespace Billing.Application.Authorization;

/// <summary>Checks a user's current organization membership through Identity.</summary>
public interface IOrganizationMemberVerifier
{
    /// <summary>Finds the active organization membership of an active user.</summary>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The observed membership identifier, or null when Identity does not confirm it.</returns>
    /// <remarks>The result is a point-in-time observation, not an access grant.</remarks>
    Task<Guid?> FindActiveMembershipIdAsync(Guid organizationId, Guid userId, string accessToken, CancellationToken cancellationToken);
}
