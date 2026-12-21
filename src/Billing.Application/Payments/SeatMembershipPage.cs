namespace Billing.Application.Payments;

/// <summary>Contains one bounded page of proposal assignment bindings.</summary>
/// <param name="Bindings">The observed assignments.</param>
/// <param name="NextCursor">The last user identifier when another page exists, otherwise null.</param>
public sealed record SeatMembershipPage(IReadOnlyList<SeatMembershipBinding> Bindings, Guid? NextCursor);
