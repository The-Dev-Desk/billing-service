namespace Billing.Application.Payments;

/// <summary>Contains one page of reconciled dispute snapshots.</summary>
/// <param name="Disputes">The returned dispute snapshots.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
public sealed record DisputePage(IReadOnlyList<DisputeView> Disputes, string? NextCursor);
