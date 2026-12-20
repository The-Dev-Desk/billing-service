namespace Billing.Application.Payments;

/// <summary>Contains one page of reconciled refund snapshots.</summary>
/// <param name="Refunds">The returned refund snapshots.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
public sealed record RefundPage(IReadOnlyList<RefundView> Refunds, string? NextCursor);
