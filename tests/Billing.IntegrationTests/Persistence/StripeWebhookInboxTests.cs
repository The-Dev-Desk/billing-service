using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Tests durable, duplicate-safe Stripe event ingestion.</summary>
[Collection("BillingSql")]
public sealed class StripeWebhookInboxTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates inbox tests using a migrated SQL database.</summary>
    /// <param name="fixture">The isolated SQL fixture.</param>
    public StripeWebhookInboxTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Records concurrent deliveries once and identifies the others as duplicates.</summary>
    [Fact]
    public async Task RecordAsync_DeduplicatesConcurrentDeliveries()
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var providerEvent = new VerifiedProviderEvent(reference, "invoice.paid", DateTimeOffset.UtcNow, "{\"event\":1}");
        var inbox = new StripeWebhookInbox(fixture.CreateContextFactory());

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => inbox.RecordAsync(providerEvent, CancellationToken.None)));

        Assert.Equal(1, results.Count(result => result == WebhookEnqueueResult.Recorded));
        Assert.Equal(7, results.Count(result => result == WebhookEnqueueResult.AlreadyRecorded));
        await using var context = fixture.CreateContext();
        var stored = await context.Set<StripeWebhookRecord>().SingleAsync(record => record.Reference == reference);
        Assert.Equal(providerEvent.Payload, stored.Payload);
        Assert.Equal(providerEvent.Type, stored.EventType);
    }

    /// <summary>Rejects conflicting payloads rather than acknowledging them as duplicates.</summary>
    [Fact]
    public async Task RecordAsync_RejectsConflictingDelivery()
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var occurredAt = DateTimeOffset.UtcNow;
        var inbox = new StripeWebhookInbox(fixture.CreateContextFactory());
        var first = new VerifiedProviderEvent(reference, "invoice.paid", occurredAt, "{\"event\":1}");
        var conflict = new VerifiedProviderEvent(reference, "invoice.paid", occurredAt, "{\"event\":2}");

        Assert.Equal(WebhookEnqueueResult.Recorded, await inbox.RecordAsync(first, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.RecordAsync(conflict, CancellationToken.None));
    }

    /// <summary>Preserves the case-sensitive identity of provider event identifiers.</summary>
    [Fact]
    public async Task RecordAsync_DistinguishesReferenceCase()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var occurredAt = DateTimeOffset.UtcNow;
        var inbox = new StripeWebhookInbox(fixture.CreateContextFactory());

        Assert.Equal(WebhookEnqueueResult.Recorded, await inbox.RecordAsync(
            new VerifiedProviderEvent($"evt_Aa{suffix}", "invoice.paid", occurredAt, "{}"), CancellationToken.None));
        Assert.Equal(WebhookEnqueueResult.Recorded, await inbox.RecordAsync(
            new VerifiedProviderEvent($"evt_aA{suffix}", "invoice.paid", occurredAt, "{}"), CancellationToken.None));
    }
}
