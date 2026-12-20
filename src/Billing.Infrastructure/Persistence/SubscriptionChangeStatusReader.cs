using Billing.Application.Payments;
using Billing.Infrastructure.Payments;

namespace Billing.Infrastructure.Persistence;

/// <summary>Reads and validates canonical subscription change data for an authorized status query.</summary>
public sealed class SubscriptionChangeStatusReader : ISubscriptionChangeStatusReader
{
    private readonly ISubscriptionChangeJournal journal;

    /// <summary>Creates a status reader backed by the subscription change journal.</summary>
    /// <param name="journal">The payer-scoped change journal.</param>
    public SubscriptionChangeStatusReader(ISubscriptionChangeJournal journal) => this.journal = journal ?? throw new ArgumentNullException(nameof(journal));

    /// <inheritdoc />
    public async Task<SubscriptionChangeStatusData?> FindAsync(Guid accountId, Guid operationId, CancellationToken cancellationToken)
    {
        var entry = await journal.FindAsync(accountId, operationId, cancellationToken);
        if (entry is null)
            return null;
        var request = SubscriptionChangeJournalRequest.Restore(entry);
        return new SubscriptionChangeStatusData(operationId, request.SessionReference, request.Provider.SubscriptionReference,
            request.Provider.CustomerReference, request.Purchases, request.BaselineLines, request.DesiredLines, entry.CreatedAt, entry.SubmittedAt,
            entry.Acknowledgement);
    }
}
