namespace Billing.Application.Payments;

/// <summary>Pairs an assigned user with the Identity membership observed during assignment.</summary>
/// <param name="UserId">The Identity user identifier.</param>
/// <param name="MembershipId">The observed Identity membership identifier.</param>
/// <param name="Version">The observed SQL row version.</param>
public sealed record SeatMembershipBinding(Guid UserId, Guid MembershipId, byte[] Version);
