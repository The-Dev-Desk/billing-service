using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Shares a single isolated SQL Server fixture among persistence tests.</summary>
[CollectionDefinition("BillingSql")]
public sealed class BillingSqlCollection : ICollectionFixture<SqlFixture>
{
}
