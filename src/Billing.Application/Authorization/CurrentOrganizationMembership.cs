namespace Billing.Application.Authorization;

/// <summary>Describes a point-in-time Identity membership for the authenticated user.</summary>
/// <remarks>This observation does not establish a paid seat or continuing access.</remarks>
/// <param name="UserId">The active Identity user identifier.</param>
/// <param name="OrganizationId">The active organization identifier.</param>
/// <param name="MembershipId">The active membership identifier.</param>
/// <param name="MembershipVersion">The observed membership version.</param>
public sealed record CurrentOrganizationMembership(Guid UserId, Guid OrganizationId, Guid MembershipId, long MembershipVersion);
