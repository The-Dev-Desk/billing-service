using Billing.Application.Features.BillingAccounts;
using Billing.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises payer persistence with the restricted payer runtime role.</summary>
[Collection("BillingSql")]
public sealed class PayerRuntimePermissionTests(SqlFixture fixture)
{
    /// <summary>Runs payer operations while denying unrelated mutations and database administration.</summary>
    [Fact]
    public async Task PayerRole_AllowsPayerWorkWithoutBroaderDatabaseAccess()
    {
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "payer-runtime.sql"));
        var principal = $"BillingPayerTest_{Guid.NewGuid():N}";
        await using var admin = fixture.CreateContext();
        await admin.Database.ExecuteSqlRawAsync(script);
        try
        {
            await Assert.ThrowsAsync<SqlException>(() => admin.Database.ExecuteSqlRawAsync(script));
            await admin.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @principal sysname = {principal};
                DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@principal) + N' WITHOUT LOGIN;'
                    + N'ALTER ROLE BillingPayerRuntime ADD MEMBER ' + QUOTENAME(@principal) + N';';
                EXEC(@sql);
                """);

            var connectionString = new SqlConnectionStringBuilder(fixture.ConnectionString) { Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(connectionString)
                .AddInterceptors(new SqlFixture.ImpersonateUserInterceptor(principal)).Options;
            var contexts = new PooledDbContextFactory<BillingDbContext>(options);
            var store = new BillingAccountStore(contexts);
            var authority = Guid.NewGuid();
            var organization = Guid.NewGuid();
            var accounts = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => store.GetOrCreateForAuthorityAsync(authority, CancellationToken.None)));
            var account = Assert.IsType<BillingAccount>(accounts[0]);
            Assert.All(accounts, value => Assert.Equal(account, value));
            Assert.Equal(OrganizationLinkResult.Linked, await store.LinkAsync(account.Id, organization, CancellationToken.None));
            Assert.Equal(OrganizationLinkResult.AlreadyLinked, await store.LinkAsync(account.Id, organization, CancellationToken.None));
            Assert.Equal(account, await store.FindAsync(account.Id, CancellationToken.None));
            Assert.Equal(account, await store.FindByOrganizationAsync(organization, CancellationToken.None));
            Assert.True(await store.IsLinkedAsync(account.Id, organization, CancellationToken.None));
            Assert.Contains(organization, (await store.ListOrganizationsAsync(account.Id, null, CancellationToken.None)).OrganizationIds);

            await using var restricted = await contexts.CreateDbContextAsync();
            await restricted.Database.OpenConnectionAsync();
            await using var command = restricted.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT USER_NAME(), IS_ROLEMEMBER('db_owner'), HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE')";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(principal, reader.GetString(0));
                Assert.Equal(0, reader.GetInt32(1));
                Assert.Equal(0, reader.GetInt32(2));
            }
            foreach (var sql in new[]
            {
                "UPDATE dbo.BillingAccounts SET CustomerReference = N'forbidden'",
                "DELETE FROM dbo.BillingOrganizations",
                "SELECT * FROM dbo.StripeWebhookEvents",
                "CREATE TABLE dbo.PayerRuntimeForbidden (Id int)"
            })
                Assert.Contains((await Assert.ThrowsAsync<SqlException>(() => restricted.Database.ExecuteSqlRawAsync(sql))).Number,
                    new[] { 229, 230, 262, 1088 });
        }
        finally
        {
            await admin.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @principal sysname = {principal};
                DECLARE @sql nvarchar(max) = N'DROP USER ' + QUOTENAME(@principal);
                IF DATABASE_PRINCIPAL_ID(@principal) IS NOT NULL
                    EXEC(@sql);
                DROP ROLE BillingPayerRuntime;
                """);
        }
    }
}
