using Billing.Application.Payments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Stores verified Stripe events in the SQL Server inbox.</summary>
/// <remarks>Processing, retention, access controls, and recovery must be configured separately.</remarks>
public sealed class StripeWebhookInbox : IWebhookInbox
{
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates an inbox using a context factory.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    public StripeWebhookInbox(IDbContextFactory<BillingDbContext> contexts)
    {
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));
    }

    /// <inheritdoc />
    public async Task<WebhookEnqueueResult> RecordAsync(VerifiedProviderEvent providerEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerEvent);
        if (string.IsNullOrWhiteSpace(providerEvent.Reference) || providerEvent.Reference.Length > 255 ||
            providerEvent.Reference != providerEvent.Reference.Trim() || string.IsNullOrWhiteSpace(providerEvent.Type) ||
            providerEvent.Type.Length > 255 || string.IsNullOrEmpty(providerEvent.Payload))
            throw new ArgumentException("The verified event has invalid identifying information or payload.", nameof(providerEvent));

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = providerEvent.Reference,
            EventType = providerEvent.Type,
            OccurredAt = providerEvent.OccurredAt,
            ReceivedAt = DateTimeOffset.UtcNow,
            Payload = providerEvent.Payload
        });

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return WebhookEnqueueResult.Recorded;
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            context.ChangeTracker.Clear();
            var existing = await context.Set<StripeWebhookRecord>().AsNoTracking()
                .SingleOrDefaultAsync(record => record.Reference == providerEvent.Reference, cancellationToken);
            if (existing is null || existing.Reference != providerEvent.Reference || existing.EventType != providerEvent.Type ||
                existing.OccurredAt != providerEvent.OccurredAt || existing.Payload != providerEvent.Payload)
                throw new InvalidOperationException("A Stripe event identifier conflicts with a different recorded event.", exception);
            return WebhookEnqueueResult.AlreadyRecorded;
        }
    }
}
