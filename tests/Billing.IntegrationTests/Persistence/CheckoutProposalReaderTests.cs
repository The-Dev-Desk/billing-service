using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Tests reading proposed allocations from the Checkout journal.</summary>
[Collection("BillingSql")]
public sealed class CheckoutProposalReaderTests
{
    private readonly SqlFixture fixture;

    /// <summary>Creates proposal reader tests using a migrated database.</summary>
    /// <param name="fixture">The SQL Server fixture.</param>
    public CheckoutProposalReaderTests(SqlFixture fixture) => this.fixture = fixture;

    /// <summary>Reads both canonical request versions without presenting the draft as payment.</summary>
    /// <param name="version">The canonical format version.</param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Find_ReadsCurrentProposalAndRecordedFlag(int version)
    {
        var account = await CreateAccountAsync();
        var other = await CreateAccountAsync();
        var organization = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(account, ExternalOperationKind.Checkout, operation, Request(version, organization), CancellationToken.None);
        var reader = new CheckoutProposalReader(fixture.CreateContextFactory());
        Assert.Null(await reader.FindAsync(other, CancellationToken.None));
        var pending = await reader.FindAsync(account, CancellationToken.None);
        Assert.NotNull(pending);
        Assert.Equal(operation, pending.OperationId);
        Assert.False(pending.SessionRecorded);
        Assert.Equal(version == 3 ? "cs_test_previous" : null, pending.PreviousSessionReference);
        Assert.DoesNotContain("previousSession", JsonSerializer.Serialize(pending), StringComparison.OrdinalIgnoreCase);
        var item = Assert.Single(pending.Items);
        Assert.Equal(organization, item.OrganizationId);
        Assert.Equal("reports", item.ModuleCode);
        Assert.Equal(4, item.Seats);
        Assert.True(await journal.CompleteAsync(account, ExternalOperationKind.Checkout, operation, claim.LeaseId!.Value,
            "cs_test_1", "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        Assert.True((await reader.FindAsync(account, CancellationToken.None))!.SessionRecorded);
    }

    /// <summary>Rejects unsupported, ambiguous, or corrupt journal data instead of guessing an allocation.</summary>
    /// <param name="request">The invalid journal data.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"version\":1,\"items\":[]}")]
    [InlineData("{\"version\":2,\"version\":2,\"items\":[]}")]
    [InlineData("{\"version\":3,\"items\":[]}")]
    [InlineData("{\"version\":2,\"items\":[]}")]
    [InlineData("{\"version\":2,\"items\":[{}]}")]
    [InlineData("{\"version\":3,\"previousSession\":\"cs_live_bad\",\"items\":[]}")]
    [InlineData("{\"version\":2,\"items\":[{\"OrganizationId\":\"00000000-0000-0000-0000-000000000001\",\"ModuleCode\":\"reports\",\"Seats\":0,\"PriceReference\":\"price_test\"}]}")]
    [InlineData("{\"version\":2,\"items\":[{\"OrganizationId\":\"00000000-0000-0000-0000-000000000001\",\"ModuleCode\":\"reports\",\"Seats\":1,\"PriceReference\":\"price_test\"},{\"OrganizationId\":\"00000000-0000-0000-0000-000000000001\",\"ModuleCode\":\"reports\",\"Seats\":1,\"PriceReference\":\"price_test\"}]}")]
    [InlineData("not-json")]
    public async Task Find_RejectsInvalidRequest(string request)
    {
        var account = await CreateAccountAsync();
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        await journal.ClaimAsync(account, ExternalOperationKind.Checkout, Guid.NewGuid(), request, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CheckoutProposalReader(fixture.CreateContextFactory()).FindAsync(account, CancellationToken.None));
    }

    private async Task<Guid> CreateAccountAsync()
    {
        var account = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        context.BillingAccounts.Add(new BillingAccountRecord { Id = account, AuthorityOrganizationId = Guid.NewGuid() });
        await context.SaveChangesAsync();
        return account;
    }

    private static string Request(int version, Guid organization) => JsonSerializer.Serialize(new
    {
        version, previousSession = "cs_test_previous", items = new[]
        {
            new { OrganizationId = organization, ModuleCode = "reports", Seats = 4, PriceReference = "price_reports" }
        }, successUrl = "https://example.test/success", cancelUrl = "https://example.test/cancel"
    });
}
