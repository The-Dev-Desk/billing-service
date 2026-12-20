namespace Billing.Application.Payments;

/// <summary>Reads payer-scoped journal data for a subscription change status query.</summary>
/// <remarks>Callers must authorize all affected organizations before exposing a result.</remarks>
public interface ISubscriptionChangeStatusReader
{
    /// <summary>Finds one journaled change attempt.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The journal data, or null if no operation exists for the payer.</returns>
    Task<SubscriptionChangeStatusData?> FindAsync(Guid accountId, Guid operationId, CancellationToken cancellationToken);
}
