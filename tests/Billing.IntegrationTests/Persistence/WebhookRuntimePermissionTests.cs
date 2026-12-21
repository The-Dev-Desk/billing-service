using System.Data.Common;
using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Checks webhook reconciliation using a restricted database principal.</summary>
[Collection("BillingSql")]
public sealed class WebhookRuntimePermissionTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates permission tests using the isolated SQL Server fixture.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public WebhookRuntimePermissionTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Reconciles remaining webhook projections without database-owner or DDL permissions.</summary>
    [Fact]
    public async Task Reconciliation_UsesRestrictedRuntimePrincipal()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var subscription = $"sub_{Guid.NewGuid():N}";
        var refund = $"re_{Guid.NewGuid():N}";
        var dispute = $"du_{Guid.NewGuid():N}";
        var session = $"cs_test_{Guid.NewGuid():N}";
        var refundEvent = $"evt_{Guid.NewGuid():N}";
        var disputeEvent = $"evt_{Guid.NewGuid():N}";
        var checkoutEvent = $"evt_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            context.Set<StripeWebhookRecord>().Add(CreateEvent(refundEvent, "refund.created", "refund", refund));
            context.Set<StripeWebhookRecord>().Add(CreateEvent(disputeEvent, "charge.dispute.created", "dispute", dispute));
            context.Set<StripeWebhookRecord>().Add(CreateEvent(checkoutEvent, "checkout.session.completed", "checkout.session", session));
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var checkoutOperation = Guid.NewGuid();
        var request = JsonSerializer.Serialize(new { version = 2, items = new[]
        {
            new { OrganizationId = Guid.NewGuid(), ModuleCode = "reports", Seats = 1, PriceReference = "price_reports" }
        } });
        var checkoutClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, checkoutOperation, request, CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, checkoutOperation, checkoutClaim.LeaseId!.Value,
            session, "https://checkout.stripe.com/c/pay/test", CancellationToken.None));

        var principal = $"BillingWebhookTest_{Guid.NewGuid():N}";
        await using var admin = fixture.CreateContext();
        await admin.Database.ExecuteSqlInterpolatedAsync($"DECLARE @principal sysname = {principal}; DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@principal) + N' WITHOUT LOGIN'; EXEC(@sql);");
        try
        {
            await admin.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @principal sysname = {principal};
                DECLARE @quoted nvarchar(258) = QUOTENAME(@principal);
                EXEC(N'GRANT SELECT, UPDATE ON OBJECT::dbo.StripeWebhookEvents TO ' + @quoted + N';'
                    + N'GRANT SELECT, INSERT, UPDATE ON OBJECT::dbo.RefundSnapshots TO ' + @quoted + N';'
                    + N'GRANT SELECT, INSERT, UPDATE ON OBJECT::dbo.DisputeSnapshots TO ' + @quoted + N';'
                    + N'GRANT SELECT, INSERT, UPDATE ON OBJECT::dbo.CheckoutCompletions TO ' + @quoted + N';'
                    + N'GRANT SELECT ON OBJECT::dbo.BillingAccounts TO ' + @quoted + N';'
                    + N'GRANT SELECT ON OBJECT::dbo.ExternalOperations TO ' + @quoted + N';');
                """);
            var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connectionString)
                .AddInterceptors(new ImpersonateUserInterceptor(principal)).Options;
            var contexts = new PooledDbContextFactory<BillingDbContext>(options);
            await using (var restricted = await contexts.CreateDbContextAsync())
            {
                await restricted.Database.OpenConnectionAsync();
                await using var command = restricted.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT USER_NAME(), IS_ROLEMEMBER('db_owner'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE')";
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(principal, reader.GetString(0));
                Assert.Equal(0, reader.GetInt32(1));
                Assert.Equal(0, reader.GetInt32(2));
            }
            var refunds = new RefundEventProcessor(contexts, new TestRefundSource(refund, customer), TimeProvider.System);
            var disputes = new DisputeEventProcessor(contexts, new TestDisputeSource(dispute, customer), TimeProvider.System);
            var checkouts = new CheckoutCompletionEventProcessor(contexts, new TestCheckoutSource(session, customer, subscription), TimeProvider.System);

            Assert.Equal(WebhookEventProcessResult.Refreshed, await refunds.ProcessNextAsync(CancellationToken.None));
            Assert.Equal(WebhookEventProcessResult.Refreshed, await disputes.ProcessNextAsync(CancellationToken.None));
            Assert.Equal(WebhookEventProcessResult.Refreshed, await checkouts.ProcessNextAsync(CancellationToken.None));
            var laterRefundEvent = $"evt_{Guid.NewGuid():N}";
            var laterDisputeEvent = $"evt_{Guid.NewGuid():N}";
            var laterCheckoutEvent = $"evt_{Guid.NewGuid():N}";
            admin.Set<StripeWebhookRecord>().Add(CreateEvent(laterRefundEvent, "refund.updated", "refund", refund));
            admin.Set<StripeWebhookRecord>().Add(CreateEvent(laterDisputeEvent, "charge.dispute.updated", "dispute", dispute));
            admin.Set<StripeWebhookRecord>().Add(CreateEvent(laterCheckoutEvent, "checkout.session.completed", "checkout.session", session));
            await admin.SaveChangesAsync();
            Assert.Equal(WebhookEventProcessResult.Refreshed, await refunds.ProcessNextAsync(CancellationToken.None));
            Assert.Equal(WebhookEventProcessResult.Refreshed, await disputes.ProcessNextAsync(CancellationToken.None));
            Assert.Equal(WebhookEventProcessResult.Refreshed, await checkouts.ProcessNextAsync(CancellationToken.None));
            await using var verify = fixture.CreateContext();
            var refundSnapshot = await verify.Set<RefundSnapshotRecord>().SingleAsync(item => item.Reference == refund);
            var disputeSnapshot = await verify.Set<DisputeSnapshotRecord>().SingleAsync(item => item.Reference == dispute);
            var checkoutSnapshot = await verify.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            Assert.Equal(accountId, refundSnapshot.BillingAccountId);
            Assert.Equal(laterRefundEvent, refundSnapshot.LastEventReference);
            Assert.Equal(accountId, disputeSnapshot.BillingAccountId);
            Assert.Equal(laterDisputeEvent, disputeSnapshot.LastEventReference);
            Assert.Equal(accountId, checkoutSnapshot.BillingAccountId);
            Assert.Equal(laterCheckoutEvent, checkoutSnapshot.LastEventReference);
        }
        finally
        {
            await admin.Database.ExecuteSqlInterpolatedAsync($"DECLARE @principal sysname = {principal}; DECLARE @sql nvarchar(max) = N'DROP USER ' + QUOTENAME(@principal); EXEC(@sql);");
        }
    }

    private sealed class TestCheckoutSource(string session, string customer, string subscription) : ICheckoutStatusSource
    {
        public Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Assert.Equal(session, reference);
            Assert.Equal(customer, customerReference);
            return Task.FromResult(new CheckoutSessionStatus(session, "complete", "unpaid", subscription));
        }
    }

    private sealed class TestDisputeSource(string dispute, string customer) : IDisputeStateSource
    {
        public Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(dispute, reference);
            return Task.FromResult(new ProviderDisputeState(dispute, customer, "ch_test_1", "pi_test_1", "needs_response", "usd", 100,
                DateTimeOffset.FromUnixTimeSeconds(1700000000), null));
        }
    }

    private sealed class TestRefundSource(string refund, string customer) : IRefundStateSource
    {
        public Task<ProviderRefundState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(refund, reference);
            return Task.FromResult(new ProviderRefundState(refund, customer, "ch_test_1", "pi_test_1", "succeeded", "usd", 100,
                DateTimeOffset.FromUnixTimeSeconds(1700000000)));
        }
    }

    private static StripeWebhookRecord CreateEvent(string id, string type, string objectType, string objectReference)
    {
        var now = DateTimeOffset.UtcNow;
        return new StripeWebhookRecord
        {
            Reference = id,
            EventType = type,
            OccurredAt = now,
            ReceivedAt = now,
            Payload = JsonSerializer.Serialize(new
            {
                id, type, @object = "event", livemode = false,
                data = new { @object = new { id = objectReference, @object = objectType } }
            })
        };
    }

    private sealed class ImpersonateUserInterceptor(string principal) : DbConnectionInterceptor
    {
        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "EXECUTE AS USER = @principal";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@principal";
            parameter.Value = principal;
            command.Parameters.Add(parameter);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
