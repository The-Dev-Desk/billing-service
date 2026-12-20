namespace Billing.Application.Payments;

/// <summary>Reads refund snapshots for an already-authorized payer and customer.</summary>
public interface IRefundSnapshotReader
{
    /// <summary>Reads a bounded page of reconciled refunds.</summary>
    /// <param name="accountId">The authorized billing account identifier.</param>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="startingAfter">The refund cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded refund page.</returns>
    Task<RefundPage> ListAsync(Guid accountId, string customerReference, string? startingAfter, CancellationToken cancellationToken);
}
