using Billing.Application.Payments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Coordinates one customer and one current Checkout operation per payer.</summary>
/// <remarks>Clock synchronization, sensitive result storage, and reconciliation require production hardening.</remarks>
public sealed class ExternalOperationJournal : IExternalOperationJournal, ICheckoutSessionLookup, ICheckoutReplacementJournal
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AutomaticRetryWindow = TimeSpan.FromHours(23);
    private readonly IDbContextFactory<BillingDbContext> contexts;
    private readonly TimeProvider timeProvider;

    /// <summary>Creates a journal backed by the Billing database.</summary>
    /// <param name="contexts">The database context factory.</param>
    /// <param name="timeProvider">The clock used for leases and retry limits.</param>
    public ExternalOperationJournal(IDbContextFactory<BillingDbContext> contexts, TimeProvider timeProvider)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public async Task<string?> FindCompletedCustomerAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var state = await context.BillingAccounts.AsNoTracking().Where(account => account.Id == accountId)
            .Select(account => new
            {
                account.CustomerReference,
                JournalReference = context.Set<ExternalOperationRecord>().Where(operation => operation.BillingAccountId == account.Id &&
                    operation.Kind == (int)ExternalOperationKind.Customer).Select(operation => operation.ResultReference).SingleOrDefault()
            }).SingleOrDefaultAsync(cancellationToken);
        if (state is null)
            throw new InvalidOperationException("The payer no longer exists.");
        if (!string.Equals(state.CustomerReference, state.JournalReference, StringComparison.Ordinal))
            throw new InvalidOperationException("The payer and journal have conflicting provider customer associations.");
        return state.CustomerReference;
    }

    /// <inheritdoc />
    public async Task<string?> FindCompletedSessionAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        return await context.Set<ExternalOperationRecord>().AsNoTracking()
            .Where(operation => operation.BillingAccountId == accountId && operation.Kind == (int)ExternalOperationKind.Checkout)
            .Select(operation => operation.ResultReference).SingleOrDefaultAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<ExternalOperationClaim> ClaimAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, string requestData,
        CancellationToken cancellationToken) => ClaimCoreAsync(accountId, kind, operationId, requestData, false, cancellationToken);

    /// <inheritdoc />
    public Task<ExternalOperationClaim> ClaimExistingCheckoutAsync(Guid accountId, Guid operationId, string requestData,
        CancellationToken cancellationToken) => ClaimCoreAsync(accountId, ExternalOperationKind.Checkout, operationId, requestData, true, cancellationToken);

    private async Task<ExternalOperationClaim> ClaimCoreAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, string requestData,
        bool existingOnly, CancellationToken cancellationToken)
    {
        Validate(accountId, kind, operationId);
        if (string.IsNullOrEmpty(requestData) || requestData.Length > 16000)
            throw new ArgumentException("Canonical operation parameters are required and must be at most 16000 characters.", nameof(requestData));

        var now = timeProvider.GetUtcNow();
        var retryCutoff = now - AutomaticRetryWindow;
        var leaseId = Guid.NewGuid();
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var operations = context.Set<ExternalOperationRecord>();
        var existing = await FindAsync(context, accountId, kind, cancellationToken);
        if (existing is null && kind == ExternalOperationKind.Customer)
        {
            var account = await context.BillingAccounts.AsNoTracking().Where(item => item.Id == accountId)
                .Select(item => new { item.CustomerReference }).SingleOrDefaultAsync(cancellationToken);
            if (account is null)
                throw new InvalidOperationException("The payer no longer exists.");
            if (account.CustomerReference is not null)
            {
                existing = await FindAsync(context, accountId, kind, cancellationToken);
                if (existing is null)
                    throw new InvalidOperationException("The payer has an unjournaled customer association requiring reconciliation.");
            }
        }
        if (existing is null)
        {
            if (existingOnly)
                return new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict);
            operations.Add(new ExternalOperationRecord
            {
                BillingAccountId = accountId,
                Kind = (int)kind,
                OperationId = operationId,
                RequestData = requestData,
                CreatedAt = now,
                LeaseId = leaseId,
                LeaseExpiresAt = now + LeaseDuration
            });
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, leaseId);
            }
            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                context.ChangeTracker.Clear();
                existing = await FindAsync(context, accountId, kind, cancellationToken);
                if (existing is null)
                    throw new InvalidOperationException("The operation could not be resolved after a concurrent insert.", exception);
            }
        }

        var state = Inspect(existing, operationId, requestData, now);
        if (state.Status != ExternalOperationClaimStatus.Acquired)
        {
            if (kind == ExternalOperationKind.Customer && state.Status == ExternalOperationClaimStatus.Completed)
                await VerifyCustomerAssociationAsync(context, accountId, state.ResultReference!, cancellationToken);
            return state;
        }

        var updated = await operations.Where(operation => operation.BillingAccountId == accountId && operation.Kind == (int)kind &&
                operation.OperationId == operationId && operation.ResultReference == null && operation.CreatedAt <= now &&
                operation.CreatedAt > retryCutoff && (operation.LeaseExpiresAt == null || operation.LeaseExpiresAt <= now))
            .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.LeaseId, leaseId)
                .SetProperty(operation => operation.LeaseExpiresAt, now + LeaseDuration), cancellationToken);
        if (updated == 1)
            return new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, leaseId);

        existing = await FindAsync(context, accountId, kind, cancellationToken);
        if (existing is null)
            return existingOnly ? new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict)
                : throw new InvalidOperationException("The provider operation disappeared during lease acquisition.");
        var current = Inspect(existing, operationId, requestData, now);
        if (kind == ExternalOperationKind.Customer && current.Status == ExternalOperationClaimStatus.Completed)
            await VerifyCustomerAssociationAsync(context, accountId, current.ResultReference!, cancellationToken);
        return current.Status == ExternalOperationClaimStatus.Acquired
            ? new ExternalOperationClaim(ExternalOperationClaimStatus.Busy) : current;
    }

    /// <inheritdoc />
    public async Task<ExternalOperationClaim> ClaimReplacementAsync(Guid accountId, string previousReference, Guid operationId,
        string requestData, CancellationToken cancellationToken)
    {
        Validate(accountId, ExternalOperationKind.Checkout, operationId);
        if (previousReference is null || !ProviderCursor.IsValid(previousReference, "cs_test_"))
            throw new ArgumentException("A valid previous Checkout session is required.", nameof(previousReference));
        if (string.IsNullOrEmpty(requestData) || requestData.Length > 16000)
            throw new ArgumentException("Canonical operation parameters are required and must be at most 16000 characters.", nameof(requestData));

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var previous = await FindAsync(context, accountId, ExternalOperationKind.Checkout, cancellationToken);
        if (previous is null)
            return new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict);
        if (previous.OperationId == operationId)
            return await ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, requestData, cancellationToken);
        if (!string.Equals(previous.ResultReference, previousReference, StringComparison.Ordinal))
            return new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict);

        var now = timeProvider.GetUtcNow();
        var leaseId = Guid.NewGuid();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var updated = await context.Set<ExternalOperationRecord>().Where(operation => operation.BillingAccountId == accountId &&
                operation.Kind == (int)ExternalOperationKind.Checkout && operation.OperationId == previous.OperationId &&
                EF.Functions.Collate(operation.ResultReference!, "Latin1_General_100_BIN2") == previousReference &&
                !context.Set<RetiredCheckoutRecord>().Any(retired => retired.BillingAccountId == accountId && retired.OperationId == operationId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.OperationId, operationId)
                .SetProperty(operation => operation.RequestData, requestData)
                .SetProperty(operation => operation.CreatedAt, now)
                .SetProperty(operation => operation.LeaseId, leaseId)
                .SetProperty(operation => operation.LeaseExpiresAt, now + LeaseDuration)
                .SetProperty(operation => operation.ResultReference, (string?)null)
                .SetProperty(operation => operation.ResultUrl, (string?)null), cancellationToken);
        if (updated == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            var current = await FindAsync(context, accountId, ExternalOperationKind.Checkout, cancellationToken);
            return current?.OperationId == operationId
                ? await ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, requestData, cancellationToken)
                : new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict);
        }
        context.Set<RetiredCheckoutRecord>().Add(new RetiredCheckoutRecord
        {
            BillingAccountId = accountId, OperationId = previous.OperationId, RequestData = previous.RequestData,
            CreatedAt = previous.CreatedAt, SessionReference = previousReference, RetiredAt = now
        });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired, leaseId);
    }

    /// <inheritdoc />
    public async Task<bool> ReleaseCheckoutBeforeProviderCallAsync(Guid accountId, Guid operationId, Guid leaseId, CancellationToken cancellationToken)
    {
        Validate(accountId, ExternalOperationKind.Checkout, operationId);
        if (leaseId == Guid.Empty)
            throw new ArgumentException("A lease identifier is required.", nameof(leaseId));

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var updated = await context.Set<ExternalOperationRecord>().Where(operation => operation.BillingAccountId == accountId &&
                operation.Kind == (int)ExternalOperationKind.Checkout && operation.OperationId == operationId &&
                operation.LeaseId == leaseId && operation.ResultReference == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.LeaseId, (Guid?)null)
                .SetProperty(operation => operation.LeaseExpiresAt, (DateTimeOffset?)null), cancellationToken);
        return updated == 1;
    }

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(Guid accountId, ExternalOperationKind kind, Guid operationId, Guid leaseId,
        string resultReference, string? resultUrl, CancellationToken cancellationToken)
    {
        Validate(accountId, kind, operationId);
        if (leaseId == Guid.Empty)
            throw new ArgumentException("A lease identifier is required.", nameof(leaseId));
        if (string.IsNullOrWhiteSpace(resultReference) || resultReference.Length > 255 || resultReference != resultReference.Trim())
            throw new ArgumentException("A valid provider reference is required.", nameof(resultReference));
        if (kind == ExternalOperationKind.Customer && resultUrl is not null)
            throw new ArgumentException("A customer result must not contain a URL.", nameof(resultUrl));
        if (kind == ExternalOperationKind.Checkout && (resultUrl is null || resultUrl.Length > 2048 ||
            !Uri.TryCreate(resultUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)))
            throw new ArgumentException("A valid hosted HTTPS checkout URL is required.", nameof(resultUrl));

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var updated = await context.Set<ExternalOperationRecord>().Where(operation => operation.BillingAccountId == accountId &&
                operation.Kind == (int)kind && operation.OperationId == operationId && operation.LeaseId == leaseId && operation.ResultReference == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(operation => operation.ResultReference, resultReference)
                .SetProperty(operation => operation.ResultUrl, resultUrl)
                .SetProperty(operation => operation.LeaseId, (Guid?)null)
                .SetProperty(operation => operation.LeaseExpiresAt, (DateTimeOffset?)null), cancellationToken);
        if (updated == 0)
            return false;

        if (kind == ExternalOperationKind.Customer)
        {
            var accountsUpdated = await context.BillingAccounts.Where(account => account.Id == accountId &&
                    (account.CustomerReference == null || account.CustomerReference == resultReference))
                .ExecuteUpdateAsync(setters => setters.SetProperty(account => account.CustomerReference, resultReference), cancellationToken);
            if (accountsUpdated != 1)
                throw new InvalidOperationException("The payer has a conflicting provider customer association.");
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static ExternalOperationClaim Inspect(ExternalOperationRecord operation, Guid operationId, string requestData, DateTimeOffset now)
    {
        if (operation.OperationId != operationId || !string.Equals(operation.RequestData, requestData, StringComparison.Ordinal))
            return new ExternalOperationClaim(ExternalOperationClaimStatus.Conflict);
        if (operation.ResultReference is not null)
            return new ExternalOperationClaim(ExternalOperationClaimStatus.Completed, ResultReference: operation.ResultReference, ResultUrl: operation.ResultUrl);
        if (operation.CreatedAt > now || now - operation.CreatedAt >= AutomaticRetryWindow)
            return new ExternalOperationClaim(ExternalOperationClaimStatus.NeedsReconciliation);
        return operation.LeaseExpiresAt > now
            ? new ExternalOperationClaim(ExternalOperationClaimStatus.Busy)
            : new ExternalOperationClaim(ExternalOperationClaimStatus.Acquired);
    }

    private static Task<ExternalOperationRecord?> FindAsync(BillingDbContext context, Guid accountId, ExternalOperationKind kind,
        CancellationToken cancellationToken) => context.Set<ExternalOperationRecord>().AsNoTracking()
            .SingleOrDefaultAsync(operation => operation.BillingAccountId == accountId && operation.Kind == (int)kind, cancellationToken);

    private static async Task VerifyCustomerAssociationAsync(BillingDbContext context, Guid accountId, string reference,
        CancellationToken cancellationToken)
    {
        var account = await context.BillingAccounts.AsNoTracking().Where(item => item.Id == accountId)
            .Select(item => new { item.CustomerReference }).SingleOrDefaultAsync(cancellationToken);
        if (account is null || !string.Equals(account.CustomerReference, reference, StringComparison.Ordinal))
            throw new InvalidOperationException("The payer and journal have conflicting provider customer associations.");
    }

    private static void Validate(Guid accountId, ExternalOperationKind kind, Guid operationId)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        if (operationId == Guid.Empty)
            throw new ArgumentException("An operation identifier is required.", nameof(operationId));
        if (kind is not (ExternalOperationKind.Customer or ExternalOperationKind.Checkout))
            throw new ArgumentOutOfRangeException(nameof(kind));
    }
}
