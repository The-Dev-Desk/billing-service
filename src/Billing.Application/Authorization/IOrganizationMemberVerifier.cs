namespace Billing.Application.Authorization;

/// <summary>Checks a user's current organization membership through Identity.</summary>
public interface IOrganizationMemberVerifier
{
    /// <summary>Checks whether an active user currently has an active organization membership.</summary>
    /// <param name="organizationId">The organization identifier.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether Identity currently confirms an active user and membership.</returns>
    /// <remarks>The result is a point-in-time observation, not an access grant.</remarks>
    Task<bool> IsActiveMemberAsync(Guid organizationId, Guid userId, string accessToken, CancellationToken cancellationToken);
}
