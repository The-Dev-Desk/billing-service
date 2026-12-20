using System.Data;
using System.Text.Json;
using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Stripe;

namespace Billing.Infrastructure.Persistence;

/// <summary>Provides the shared transaction, locking, and retry policy for development webhook projections.</summary>
internal sealed class WebhookReconciliation(IDbContextFactory<BillingDbContext> contexts, TimeProvider clock)
{
    private const int MaximumAttempts = 5;
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Processes the next eligible event using a transaction-owned lock.</summary>
    /// <param name="lockResource">The SQL application lock resource for the projection.</param>
    /// <param name="filter">A filter selecting event types supported by the projection.</param>
    /// <param name="reconcile">The projection operation, including the provider request.</param>
    /// <param name="cancellationToken">The host shutdown token.</param>
    /// <returns>The processing outcome.</returns>
    internal async Task<WebhookEventProcessResult> ProcessNextAsync(string lockResource,
        Func<IQueryable<StripeWebhookRecord>, IQueryable<StripeWebhookRecord>> filter,
        Func<BillingDbContext, StripeWebhookRecord, CancellationToken, Task> reconcile, CancellationToken cancellationToken)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (!await TryAcquireLockAsync(context, transaction, lockResource, cancellationToken))
            return WebhookEventProcessResult.Busy;
        var now = clock.GetUtcNow();
        var candidates = context.Set<StripeWebhookRecord>().Where(item => item.ProcessingState == null &&
            (item.NextAttemptAt == null || item.NextAttemptAt <= now));
        var record = await filter(candidates).OrderBy(item => item.ReceivedAt).ThenBy(item => item.Reference).FirstOrDefaultAsync(cancellationToken);
        if (record is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return WebhookEventProcessResult.Idle;
        }

        try
        {
            await reconcile(context, record, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return await RecordFailureAsync(context, transaction, record, "invalid-data", true, cancellationToken);
        }
        catch (StripeException exception)
        {
            var statusCode = (int)exception.HttpStatusCode;
            var category = statusCode == 429 ? "provider-rate-limited" :
                statusCode == 0 || statusCode >= 500 ? "provider-unavailable" : "provider-rejected";
            return await RecordFailureAsync(context, transaction, record, category, false, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return await RecordFailureAsync(context, transaction, record, "provider-unavailable", false, cancellationToken);
        }
        catch (CustomerAssociationPendingException)
        {
            return await RecordFailureAsync(context, transaction, record, "customer-not-ready", false, cancellationToken);
        }
        catch (CheckoutAssociationPendingException)
        {
            return await RecordFailureAsync(context, transaction, record, "checkout-not-ready", false, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return await RecordFailureAsync(context, transaction, record, "provider-timeout", false, cancellationToken);
        }

        record.ProcessingState = "processed";
        record.ProcessedAt = clock.GetUtcNow();
        record.NextAttemptAt = null;
        record.LastFailureCategory = null;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return WebhookEventProcessResult.Refreshed;
    }

    /// <summary>Bounds a provider request without imposing the timeout on database operations.</summary>
    /// <typeparam name="T">The provider response type.</typeparam>
    /// <param name="request">The provider request.</param>
    /// <param name="cancellationToken">The host shutdown token.</param>
    /// <returns>The provider response.</returns>
    internal static async Task<T> RequestProviderAsync<T>(Func<CancellationToken, Task<T>> request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        return await request(timeout.Token);
    }

    /// <summary>Validates an inbox event envelope and extracts the provider object identifier.</summary>
    /// <param name="record">The stored verified event.</param>
    /// <param name="objectType">The expected Stripe object type.</param>
    /// <param name="eventPrefix">The exact supported event type prefix.</param>
    /// <param name="validateReference">The identifier validator.</param>
    /// <returns>The provider object identifier.</returns>
    internal static string ReadObjectReference(StripeWebhookRecord record, string objectType, string eventPrefix, Func<string?, bool> validateReference)
    {
        try
        {
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !Matches(root, "id", record.Reference) || !Matches(root, "type", record.EventType) ||
                !Matches(root, "object", "event") || !root.TryGetProperty("livemode", out var liveMode) || liveMode.ValueKind != JsonValueKind.False ||
                !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("object", out var item) || item.ValueKind != JsonValueKind.Object ||
                !Matches(item, "object", objectType) || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("The stored event does not contain a valid test-mode object envelope.");
            var reference = id.GetString();
            if (reference is null || !validateReference(reference) || !record.EventType.StartsWith(eventPrefix, StringComparison.Ordinal))
                throw new InvalidDataException("The stored event does not contain a valid object reference.");
            return reference;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The stored event payload is invalid JSON.", exception);
        }
    }

    /// <summary>Resolves an account only when its journaled provider customer association is complete.</summary>
    /// <param name="context">The current transactional context.</param>
    /// <param name="customerReference">The provider customer identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The associated account.</returns>
    internal static async Task<BillingAccountRecord> FindAccountAsync(BillingDbContext context, string customerReference, CancellationToken cancellationToken)
    {
        var account = await context.BillingAccounts.SingleOrDefaultAsync(item => item.CustomerReference == customerReference, cancellationToken);
        if (account is null || !string.Equals(account.CustomerReference, customerReference, StringComparison.Ordinal))
            throw new CustomerAssociationPendingException();
        var operation = await context.Set<ExternalOperationRecord>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Customer, cancellationToken);
        if (operation is null || operation.OperationId != account.Id || operation.RequestData != "customer-v1" ||
            !string.Equals(operation.ResultReference, customerReference, StringComparison.Ordinal))
            throw new CustomerAssociationPendingException();
        return account;
    }

    /// <summary>Finds the unique completed Checkout operation and its journaled payer customer.</summary>
    /// <param name="context">The current transactional context.</param>
    /// <param name="sessionReference">The verified event's provider session identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded operation and matching account.</returns>
    internal static async Task<(ExternalOperationRecord Operation, BillingAccountRecord Account)> FindCheckoutAsync(
        BillingDbContext context, string sessionReference, CancellationToken cancellationToken)
    {
        var matches = await context.Set<ExternalOperationRecord>().AsNoTracking()
            .Where(item => item.Kind == (int)ExternalOperationKind.Checkout &&
                EF.Functions.Collate(item.ResultReference!, "Latin1_General_100_BIN2") == sessionReference)
            .Take(2).ToArrayAsync(cancellationToken);
        if (matches.Length == 0)
            throw new CheckoutAssociationPendingException();
        if (matches.Length != 1)
            throw new InvalidDataException("The Checkout session has conflicting journal associations.");
        var operation = matches[0];
        var customer = await context.BillingAccounts.AsNoTracking().Where(item => item.Id == operation.BillingAccountId)
            .Select(item => item.CustomerReference).SingleOrDefaultAsync(cancellationToken);
        if (customer is null)
            throw new CustomerAssociationPendingException();
        var account = await FindAccountAsync(context, customer, cancellationToken);
        if (account.Id != operation.BillingAccountId)
            throw new InvalidDataException("The Checkout session has a conflicting payer association.");
        return (operation, account);
    }

    private static bool Matches(JsonElement element, string propertyName, string expected) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String &&
        string.Equals(property.GetString(), expected, StringComparison.Ordinal);

    private static async Task<bool> TryAcquireLockAsync(BillingDbContext context, IDbContextTransaction transaction, string resource, CancellationToken cancellationToken)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandType = CommandType.Text;
        command.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0, @DbPrincipal = N'public'; SELECT @result;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.Value = resource;
        command.Parameters.Add(parameter);
        var result = (int)(await command.ExecuteScalarAsync(cancellationToken) ?? throw new InvalidOperationException("The reconciliation lock returned no result."));
        if (result == -1)
            return false;
        if (result < 0)
            throw new InvalidOperationException("The reconciliation database lock could not be acquired.");
        return true;
    }

    private async Task<WebhookEventProcessResult> RecordFailureAsync(BillingDbContext context, IDbContextTransaction transaction,
        StripeWebhookRecord record, string category, bool permanent, CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();
        context.Attach(record);
        record.AttemptCount++;
        record.LastFailureCategory = category;
        if (permanent || record.AttemptCount >= MaximumAttempts)
        {
            record.ProcessingState = "failed";
            record.NextAttemptAt = null;
        }
        else
        {
            var delaySeconds = Math.Min(300, 30 * (1 << (record.AttemptCount - 1)));
            record.NextAttemptAt = clock.GetUtcNow().AddSeconds(delaySeconds);
        }
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return record.ProcessingState == "failed" ? WebhookEventProcessResult.Failed : WebhookEventProcessResult.RetryScheduled;
    }

    private sealed class CustomerAssociationPendingException : Exception;
    private sealed class CheckoutAssociationPendingException : Exception;
}
