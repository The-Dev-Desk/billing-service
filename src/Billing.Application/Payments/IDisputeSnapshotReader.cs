namespace Billing.Application.Payments;

/// <summary>Reads dispute snapshots for an already-authorized payer and customer.</summary>
public interface IDisputeSnapshotReader
{
    /// <summary>Reads a bounded page of reconciled disputes.</summary>
    /// <param name="accountId">The authorized billing account identifier.</param>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="startingAfter">The dispute cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded dispute page.</returns>
    Task<DisputePage> ListAsync(Guid accountId, string customerReference, string? startingAfter, CancellationToken cancellationToken);
}
