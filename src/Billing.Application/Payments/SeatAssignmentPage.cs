namespace Billing.Application.Payments;

/// <summary>Contains one bounded page of user assignments, not entitlement decisions.</summary>
/// <param name="UserIds">The assigned Identity user identifiers.</param>
/// <param name="NextCursor">The last user identifier when another page exists, otherwise null.</param>
public sealed record SeatAssignmentPage(IReadOnlyList<Guid> UserIds, Guid? NextCursor);
