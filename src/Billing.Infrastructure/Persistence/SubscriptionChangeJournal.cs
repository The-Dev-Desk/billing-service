using Billing.Application.Payments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Fences one unresolved change submission per recorded Checkout subscription.</summary>
/// <remarks>There is deliberately no automatic release or completion: submitted and uncertain changes require provider reconciliation.</remarks>
public sealed class SubscriptionChangeJournal : ISubscriptionChangeJournal
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AutomaticRetryWindow = TimeSpan.FromHours(23);
    private readonly IDbContextFactory<BillingDbContext> contexts;
    private readonly TimeProvider clock;

    /// <summary>Creates a subscription change journal.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    /// <param name="clock">The lease and retry clock.</param>
    public SubscriptionChangeJournal(IDbContextFactory<BillingDbContext> contexts, TimeProvider clock)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <inheritdoc />
    public async Task<SubscriptionChangeJournalEntry?> FindAsync(Guid accountId, Guid operationId, CancellationToken cancellationToken)
    {
        Validate(accountId, operationId);
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var item = await FindAsync(context, accountId, operationId, cancellationToken);
        if (item is null)
            return null;
        var acknowledgement = item.SubmittedAt is null ? null : new SubscriptionChangeAcknowledgement(item.ObservedHasPendingUpdate,
            item.ObservedPendingUpdateExpiresAt, item.ObservedLatestInvoiceReported, item.ObservedLatestInvoiceReference, item.ObservedPendingMarkerMatches);
        return new SubscriptionChangeJournalEntry(item.BillingAccountId, item.OperationId, item.SubscriptionReference, item.RequestData,
            item.CreatedAt, item.LeaseExpiresAt, item.SubmittedAt, acknowledgement);
    }

    /// <inheritdoc />
    public async Task<SubscriptionChangeClaim> ClaimAsync(Guid accountId, string subscriptionReference, Guid operationId, string requestData,
        CancellationToken cancellationToken)
    {
        Validate(accountId, operationId);
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(subscriptionReference));
        if (string.IsNullOrEmpty(requestData) || requestData.Length > SubscriptionChangeJournalLimits.MaximumRequestLength)
            throw new ArgumentException("Canonical parameters of at most 16000 characters are required.", nameof(requestData));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var association = await context.Set<CheckoutCompletionRecord>().AsNoTracking()
            .Where(item => item.BillingAccountId == accountId && item.SubscriptionReference == subscriptionReference)
            .Select(item => new
            {
                item.CustomerReference,
                AccountCustomer = context.BillingAccounts.Where(account => account.Id == accountId).Select(account => account.CustomerReference).SingleOrDefault(),
                JournalCustomer = context.Set<ExternalOperationRecord>().Where(operation => operation.BillingAccountId == accountId &&
                    operation.Kind == (int)ExternalOperationKind.Customer).Select(operation => operation.ResultReference).SingleOrDefault()
            }).SingleOrDefaultAsync(cancellationToken);
        if (association is null)
            return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Conflict);
        if (string.IsNullOrWhiteSpace(association.CustomerReference) ||
            !string.Equals(association.CustomerReference, association.AccountCustomer, StringComparison.Ordinal) ||
            !string.Equals(association.CustomerReference, association.JournalCustomer, StringComparison.Ordinal))
            throw new InvalidDataException("The recorded subscription has a conflicting customer association.");

        var now = clock.GetUtcNow();
        var leaseId = Guid.NewGuid();
        var records = context.Set<SubscriptionChangeOperationRecord>();
        var existing = await FindAsync(context, accountId, operationId, cancellationToken);
        if (existing is null)
        {
            records.Add(new SubscriptionChangeOperationRecord
            {
                BillingAccountId = accountId, OperationId = operationId, SubscriptionReference = subscriptionReference,
                RequestData = requestData, CreatedAt = now, LeaseId = leaseId, LeaseExpiresAt = now + LeaseDuration
            });
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Acquired, leaseId);
            }
            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                context.ChangeTracker.Clear();
                existing = await FindAsync(context, accountId, operationId, cancellationToken);
                if (existing is null)
                {
                    if (await records.AsNoTracking().AnyAsync(item => item.SubscriptionReference == subscriptionReference, cancellationToken))
                        return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Conflict);
                    throw new InvalidOperationException("The subscription change could not be resolved after a concurrent insert.", exception);
                }
            }
        }
        var state = Inspect(existing, subscriptionReference, requestData, now);
        if (state.Status != SubscriptionChangeClaimStatus.Acquired)
            return state;
        var cutoff = now - AutomaticRetryWindow;
        var updated = await records.Where(item => item.BillingAccountId == accountId && item.OperationId == operationId &&
                item.SubscriptionReference == subscriptionReference && item.SubmittedAt == null && item.CreatedAt <= now &&
                item.CreatedAt > cutoff && (item.LeaseExpiresAt == null || item.LeaseExpiresAt <= now))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LeaseId, leaseId)
                .SetProperty(item => item.LeaseExpiresAt, now + LeaseDuration), cancellationToken);
        if (updated == 1)
            return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Acquired, leaseId);
        existing = await FindAsync(context, accountId, operationId, cancellationToken)
            ?? throw new InvalidOperationException("The subscription change disappeared during lease acquisition.");
        state = Inspect(existing, subscriptionReference, requestData, now);
        return state.Status == SubscriptionChangeClaimStatus.Acquired ? new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Busy) : state;
    }

    /// <inheritdoc />
    public async Task<bool> MarkSubmittedAsync(Guid accountId, Guid operationId, Guid leaseId, SubscriptionChangeAcknowledgement acknowledgement,
        CancellationToken cancellationToken)
    {
        Validate(accountId, operationId);
        if (leaseId == Guid.Empty)
            throw new ArgumentException("A lease identifier is required.", nameof(leaseId));
        ArgumentNullException.ThrowIfNull(acknowledgement);
        if ((acknowledgement.HasPendingUpdate == true) != acknowledgement.PendingUpdateExpiresAt.HasValue ||
            (acknowledgement.PendingMarkerMatches is not null && acknowledgement.HasPendingUpdate != true) ||
            (!acknowledgement.LatestInvoiceReported && acknowledgement.LatestInvoiceReference is not null) ||
            !InvoiceQueryService.IsValidCursor(acknowledgement.LatestInvoiceReference))
            throw new ArgumentException("The provider response observation is invalid.", nameof(acknowledgement));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var updated = await context.Set<SubscriptionChangeOperationRecord>().Where(item => item.BillingAccountId == accountId &&
                item.OperationId == operationId && item.LeaseId == leaseId && item.SubmittedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.SubmittedAt, clock.GetUtcNow())
                .SetProperty(item => item.ObservedHasPendingUpdate, acknowledgement.HasPendingUpdate)
                .SetProperty(item => item.ObservedPendingUpdateExpiresAt, acknowledgement.PendingUpdateExpiresAt)
                .SetProperty(item => item.ObservedPendingMarkerMatches, acknowledgement.PendingMarkerMatches)
                .SetProperty(item => item.ObservedLatestInvoiceReported, acknowledgement.LatestInvoiceReported)
                .SetProperty(item => item.ObservedLatestInvoiceReference, acknowledgement.LatestInvoiceReference)
                .SetProperty(item => item.LeaseId, (Guid?)null).SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null), cancellationToken);
        return updated == 1;
    }

    private static SubscriptionChangeClaim Inspect(SubscriptionChangeOperationRecord item, string subscriptionReference, string requestData, DateTimeOffset now)
    {
        if (!string.Equals(item.SubscriptionReference, subscriptionReference, StringComparison.Ordinal) ||
            !string.Equals(item.RequestData, requestData, StringComparison.Ordinal))
            return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Conflict);
        if (item.SubmittedAt is not null)
            return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Submitted);
        if (item.CreatedAt > now || now - item.CreatedAt >= AutomaticRetryWindow)
            return new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.NeedsReconciliation);
        return item.LeaseExpiresAt > now
            ? new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Busy)
            : new SubscriptionChangeClaim(SubscriptionChangeClaimStatus.Acquired);
    }

    private static Task<SubscriptionChangeOperationRecord?> FindAsync(BillingDbContext context, Guid accountId, Guid operationId,
        CancellationToken cancellationToken) => context.Set<SubscriptionChangeOperationRecord>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.BillingAccountId == accountId && item.OperationId == operationId, cancellationToken);

    private static void Validate(Guid accountId, Guid operationId)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        if (operationId == Guid.Empty)
            throw new ArgumentException("An operation identifier is required.", nameof(operationId));
    }
}
