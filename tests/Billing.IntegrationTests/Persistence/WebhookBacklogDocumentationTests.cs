using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Verifies the documented development inbox backlog query.</summary>
[Collection("BillingSql")]
public sealed class WebhookBacklogDocumentationTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates documentation tests using the isolated SQL Server fixture.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public WebhookBacklogDocumentationTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Separates supported pending, delayed and failed events from unhandled and processed events.</summary>
    [Fact]
    public async Task BacklogQuery_ClassifiesOnlyPendingAndFailedEvents()
    {
        var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"BillingBacklog_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connectionString).Options;
        await using var context = new BillingDbContext(options);
        await context.Database.MigrateAsync();
        var script = await ReadBacklogQueryAsync();

        var empty = await QueryAsync(connectionString, script);
        Assert.Equal(4, empty.Count);
        Assert.All(empty.Values, item => Assert.Equal((0L, 0L, 0L, (DateTimeOffset?)null), item));

        var now = DateTimeOffset.UtcNow;
        var oldest = now.AddMinutes(-10);
        string[] refund = ["refund.created", "refund.updated", "refund.failed", "charge.refund.updated"];
        string[] dispute = ["charge.dispute.created", "charge.dispute.updated", "charge.dispute.closed",
            "charge.dispute.funds_withdrawn", "charge.dispute.funds_reinstated"];
        string[] checkout = ["checkout.session.completed", "checkout.session.async_payment_succeeded", "checkout.session.async_payment_failed"];
        foreach (var eventType in refund.Concat(dispute).Concat(checkout))
            context.Set<StripeWebhookRecord>().Add(Event(eventType, oldest));
        context.Set<StripeWebhookRecord>().Add(Event("Refund.created", now));
        var delayed = Event("checkout.session.completed", now);
        delayed.NextAttemptAt = now.AddHours(1);
        context.Set<StripeWebhookRecord>().Add(delayed);
        var failed = Event("refund.created", now);
        failed.ProcessingState = "failed";
        failed.AttemptCount = 5;
        context.Set<StripeWebhookRecord>().Add(failed);
        var processed = Event("refund.created", now);
        processed.ProcessingState = "processed";
        processed.ProcessedAt = now;
        context.Set<StripeWebhookRecord>().Add(processed);
        await context.SaveChangesAsync();

        var result = await QueryAsync(connectionString, script);
        Assert.Equal((4L, 0L, 1L, (DateTimeOffset?)oldest), result["refund"]);
        Assert.Equal((5L, 0L, 0L, (DateTimeOffset?)oldest), result["dispute"]);
        Assert.Equal((4L, 1L, 0L, (DateTimeOffset?)oldest), result["checkout"]);
        Assert.Equal((1L, 0L, 0L, (DateTimeOffset?)now), result["unhandled"]);
    }

    private static StripeWebhookRecord Event(string eventType, DateTimeOffset receivedAt) => new()
    {
        Reference = $"evt_{Guid.NewGuid():N}", EventType = eventType, OccurredAt = receivedAt, ReceivedAt = receivedAt, Payload = "{}"
    };

    private static async Task<string> ReadBacklogQueryAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "contributing.md");
        var documentation = await File.ReadAllTextAsync(path);
        var start = documentation.IndexOf("WITH [classifications] AS (", StringComparison.Ordinal);
        Assert.True(start >= 0, "The documented backlog query was not found.");
        var end = documentation.IndexOf("```", start, StringComparison.Ordinal);
        Assert.True(end > start, "The documented backlog query has no closing fence.");
        return documentation[start..end];
    }

    private static async Task<Dictionary<string, (long Pending, long Delayed, long Failed, DateTimeOffset? Oldest)>> QueryAsync(
        string connectionString, string script)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(script, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new Dictionary<string, (long, long, long, DateTimeOffset?)>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
            result.Add(reader.GetString(0), (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4)));
        return result;
    }
}
