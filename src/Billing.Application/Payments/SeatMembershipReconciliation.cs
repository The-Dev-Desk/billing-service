namespace Billing.Application.Payments;

/// <summary>Describes one bounded, explicitly requested assignment reconciliation.</summary>
/// <param name="Removed">The number of unchanged orphaned assignments removed.</param>
/// <param name="NextCursor">The cursor for the next page, or null when the scan reached the end.</param>
public sealed record SeatMembershipReconciliation(int Removed, Guid? NextCursor);
