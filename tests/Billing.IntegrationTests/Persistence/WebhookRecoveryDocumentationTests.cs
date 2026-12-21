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
        Assert.False(await context.Set<StripeWebhookRecoveryAuditRecord>().AnyAsync(item => item.EventReference == reference));

        await ExecuteAsync(context, script, reference, projection);
        context.ChangeTracker.Clear();
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        Assert.Null(record.ProcessingState);
        Assert.Null(record.NextAttemptAt);
        Assert.Null(record.LastFailureCategory);
        Assert.Equal(0, record.AttemptCount);
        var audit = await context.Set<StripeWebhookRecoveryAuditRecord>().SingleAsync(item => item.EventReference == reference);
        Assert.Equal(eventType, audit.EventType);
        Assert.Equal(projection, audit.Projection);
        Assert.Equal(5, audit.PreviousAttemptCount);
        Assert.Equal("provider-unavailable", audit.PreviousFailureCategory);
        Assert.Equal("Provider service restored", audit.Reason);
        Assert.False(string.IsNullOrWhiteSpace(audit.OriginalLogin));
        Assert.False(string.IsNullOrWhiteSpace(audit.DatabasePrincipal));
        Assert.InRange(audit.RecoveredAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        var alreadyQueued = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, reference, projection));
        Assert.Equal(50002, alreadyQueued.Number);
        Assert.Single(await context.Set<StripeWebhookRecoveryAuditRecord>().Where(item => item.EventReference == reference).ToListAsync());
        context.Remove(record);
        context.Remove(audit);
        await context.SaveChangesAsync();
    }

    /// <summary>Rejects missing, placeholder, and oversized reasons before changing an event.</summary>
    /// <param name="reason">The invalid operator reason.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("REPLACE_WITH_NON_SENSITIVE_REASON")]
    public async Task RecoveryScript_RequiresReason(string? reason)
    {
        await using var context = fixture.CreateContext();
        var script = await ReadRecoveryScriptAsync();
        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, "evt_unused", "refund", reason));
        Assert.Equal(50003, exception.Number);
        var oversized = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, "evt_unused", "refund", new string('x', 257)));
        Assert.Equal(50003, oversized.Number);
    }

    /// <summary>Serializes concurrent retries and records only the successful transition.</summary>
    [Fact]
    public async Task RecoveryScript_ConcurrentRetriesCreateOneAudit()
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = reference, EventType = "refund.created", OccurredAt = DateTimeOffset.UtcNow, ReceivedAt = DateTimeOffset.UtcNow,
            Payload = "{}", ProcessingState = "failed", AttemptCount = 5, LastFailureCategory = "provider-unavailable"
        });
        await context.SaveChangesAsync();
        var script = await ReadRecoveryScriptAsync();
        async Task<bool> TryRecoveryAsync()
        {
            await using var candidate = fixture.CreateContext();
            try
            {
                await ExecuteAsync(candidate, script, reference, "refund");
                return true;
            }
            catch (SqlException exception) when (exception.Number == 50002)
            {
                return false;
            }
        }
        var results = await Task.WhenAll(TryRecoveryAsync(), TryRecoveryAsync());
        Assert.Single(results, result => result);
        var audit = await context.Set<StripeWebhookRecoveryAuditRecord>().SingleAsync(item => item.EventReference == reference);
        var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
        context.Entry(record).Reload();
        Assert.Null(record.ProcessingState);
        context.Remove(audit);
        context.Remove(record);
        await context.SaveChangesAsync();
    }

    /// <summary>Rolls back the requeue if the restricted operator cannot write the audit record.</summary>
    [Fact]
    public async Task RecoveryScript_RequiresAuditInsertPermission()
    {
        var reference = $"evt_{Guid.NewGuid():N}";
        var principal = $"BillingRecoveryTest_{Guid.NewGuid():N}";
        await using var context = fixture.CreateContext();
        context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
        {
            Reference = reference, EventType = "refund.created", OccurredAt = DateTimeOffset.UtcNow, ReceivedAt = DateTimeOffset.UtcNow,
            Payload = "{}", ProcessingState = "failed", AttemptCount = 5, LastFailureCategory = "provider-unavailable"
        });
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"DECLARE @principal sysname = {principal}; DECLARE @quoted nvarchar(258) = QUOTENAME(@principal); EXEC(N'CREATE USER ' + @quoted + N' WITHOUT LOGIN'); EXEC(N'GRANT SELECT, UPDATE ON OBJECT::dbo.StripeWebhookEvents TO ' + @quoted);");
        try
        {
            var script = await ReadRecoveryScriptAsync();
            await context.Database.OpenConnectionAsync();
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"EXECUTE AS USER = {principal}");
                var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(context, script, reference, "refund"));
                Assert.Equal(229, exception.Number);
            }
            finally
            {
                await context.Database.ExecuteSqlRawAsync("IF XACT_STATE() <> 0 ROLLBACK TRANSACTION; REVERT;");
                await context.Database.CloseConnectionAsync();
            }
            context.ChangeTracker.Clear();
            var record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
            Assert.Equal("failed", record.ProcessingState);
            Assert.Equal(5, record.AttemptCount);
            Assert.False(await context.Set<StripeWebhookRecoveryAuditRecord>().AnyAsync(item => item.EventReference == reference));
            await context.Database.ExecuteSqlInterpolatedAsync($"DECLARE @principal sysname = {principal}; DECLARE @sql nvarchar(max) = N'GRANT INSERT ON OBJECT::dbo.StripeWebhookRecoveryAudits TO ' + QUOTENAME(@principal); EXEC(@sql);");
            await context.Database.OpenConnectionAsync();
            try
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"EXECUTE AS USER = {principal}");
                await ExecuteAsync(context, script, reference, "refund");
            }
            finally
            {
                await context.Database.ExecuteSqlRawAsync("IF XACT_STATE() <> 0 ROLLBACK TRANSACTION; REVERT;");
                await context.Database.CloseConnectionAsync();
            }
            context.ChangeTracker.Clear();
            record = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == reference);
            Assert.Null(record.ProcessingState);
            var audit = await context.Set<StripeWebhookRecoveryAuditRecord>().SingleAsync(item => item.EventReference == reference);
            Assert.Equal(principal, audit.DatabasePrincipal);
            Assert.False(string.IsNullOrWhiteSpace(audit.OriginalLogin));
            context.Remove(record);
            context.Remove(audit);
            await context.SaveChangesAsync();
        }
        finally
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DECLARE @principal sysname = {principal}; DECLARE @sql nvarchar(max) = N'DROP USER ' + QUOTENAME(@principal); EXEC(@sql);");
        }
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
        Assert.Contains("N'REPLACE_WITH_NON_SENSITIVE_REASON'", script, StringComparison.Ordinal);
        return script.Replace("N'evt_REPLACE_WITH_TEST_EVENT_ID'", "@testEventId", StringComparison.Ordinal)
            .Replace("DECLARE @projection varchar(16) = 'refund';", "DECLARE @projection varchar(16) = @testProjection;", StringComparison.Ordinal)
            .Replace("DECLARE @reason nvarchar(max) = N'REPLACE_WITH_NON_SENSITIVE_REASON';", "DECLARE @reason nvarchar(max) = @testReason;", StringComparison.Ordinal);
    }

    private static Task<int> ExecuteAsync(BillingDbContext context, string script, string reference, string projection,
        string? reason = "Provider service restored") =>
        context.Database.ExecuteSqlRawAsync(script, new SqlParameter("@testEventId", reference), new SqlParameter("@testProjection", projection),
            new SqlParameter("@testReason", System.Data.SqlDbType.NVarChar, -1) { Value = (object?)reason ?? DBNull.Value });
}
