using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises the documented development-only event recovery procedure.</summary>
[Collection("BillingSql")]
public sealed class WebhookRecoveryDocumentationTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates documentation tests using the isolated SQL Server fixture.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public WebhookRecoveryDocumentationTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Requeues only the named failed event for the correct projection.</summary>
    /// <param name="eventType">The supported event type.</param>
    /// <param name="projection">The matching reconciliation projection.</param>
    /// <param name="wrongProjection">The nonmatching reconciliation projection.</param>
    [Theory]
    [InlineData("refund.created", "refund", "dispute")]
    [InlineData("refund.updated", "refund", "dispute")]
    [InlineData("refund.failed", "refund", "dispute")]
    [InlineData("charge.refund.updated", "refund", "dispute")]
    [InlineData("charge.dispute.created", "dispute", "refund")]
    [InlineData("charge.dispute.updated", "dispute", "refund")]
    [InlineData("charge.dispute.closed", "dispute", "refund")]
    [InlineData("charge.dispute.funds_withdrawn", "dispute", "refund")]
    [InlineData("charge.dispute.funds_reinstated", "dispute", "refund")]
    [InlineData("checkout.session.completed", "checkout", "refund")]
    [InlineData("checkout.session.async_payment_succeeded", "checkout", "refund")]
    [InlineData("checkout.session.async_payment_failed", "checkout", "refund")]
    public async Task RecoveryScript_RequiresMatchingFailedEvent(string eventType, string projection, string wrongProjection)
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = reference, EventType = eventType, OccurredAt = DateTimeOffset.UtcNow, ReceivedAt = DateTimeOffset.UtcNow,
            Payload = "{}", ProcessingState = "failed", AttemptCount = 5, LastFailureCategory = "provider-unavailable"
        });
        await context.SaveChangesAsync();
        var script = await ReadRecoveryScriptAsync();

        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, reference, wrongProjection));
        Assert.Equal(50002, exception.Number);
        var invalidProjection = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, reference, "invalid"));
        Assert.Equal(50000, invalidProjection.Number);
        context.ChangeTracker.Clear();
        Assert.Equal("failed", (await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference)).ProcessingState);

        await ExecuteAsync(context, script, reference, projection);
        context.ChangeTracker.Clear();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Null(record.NextAttemptAt);
        Assert.Null(record.LastFailureCategory);
        Assert.Equal(0, record.AttemptCount);
        context.Remove(record);
        await context.SaveChangesAsync();
    }

    /// <summary>Rejects retired projection names instead of silently requeuing their events.</summary>
    /// <param name="projection">The unsupported projection name.</param>
    [Theory]
    [InlineData("subscription")]
    [InlineData("invoice")]
    [InlineData("payment-intent")]
    public async Task RecoveryScript_RejectsUnsupportedProjection(string projection)
    {
        await using var context = fixture.CreateContext();
        var script = await ReadRecoveryScriptAsync();
        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, "evt_unused", projection));
        Assert.Equal(50000, exception.Number);
    }

    private static async Task<string> ReadRecoveryScriptAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "contributing.md");
        var documentation = await File.ReadAllTextAsync(path);
        const string startMarker = "DECLARE @eventId nvarchar(255)";
        var start = documentation.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, "The documented recovery script was not found.");
        var end = documentation.IndexOf("```", start, StringComparison.Ordinal);
        Assert.True(end > start, "The documented recovery script has no closing fence.");
        var script = documentation[start..end];
        Assert.Contains("N'evt_REPLACE_WITH_TEST_EVENT_ID'", script, StringComparison.Ordinal);
        Assert.Contains("DECLARE @projection varchar(16) = 'refund';", script, StringComparison.Ordinal);
        return script.Replace("N'evt_REPLACE_WITH_TEST_EVENT_ID'", "@testEventId", StringComparison.Ordinal)
            .Replace("DECLARE @projection varchar(16) = 'refund';", "DECLARE @projection varchar(16) = @testProjection;", StringComparison.Ordinal);
    }

    private static Task<int> ExecuteAsync(BillingDbContext context, string script, string reference, string projection) =>
        context.Database.ExecuteSqlRawAsync(script, new SqlParameter("@testEventId", reference), new SqlParameter("@testProjection", projection));
}
