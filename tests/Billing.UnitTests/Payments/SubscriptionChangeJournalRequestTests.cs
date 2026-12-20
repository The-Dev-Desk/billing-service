using System.Text.Json;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Billing.Infrastructure.Payments;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises canonical subscription-change allocation and provider request binding.</summary>
public sealed class SubscriptionChangeJournalRequestTests
{
    /// <summary>Preserves the full allocation and provider basis across reordered inputs and restoration.</summary>
    [Fact]
    public void Request_RestoresExactAllocationAndProviderRequest()
    {
        var (provider, page, purchases, catalog) = Example();
        var request = SubscriptionChangeJournalRequest.Create("cs_test_1", provider, page, purchases, catalog);
        var reordered = SubscriptionChangeJournalRequest.Create("cs_test_1", provider,
            page with { Items = page.Items.Reverse().ToArray() }, purchases.Reverse(), catalog);
        Assert.Equal(request.CanonicalData, reordered.CanonicalData);
        var restored = SubscriptionChangeJournalRequest.Restore(Entry(provider, request.CanonicalData));
        Assert.Equal(request.CanonicalData, restored.CanonicalData);
        Assert.Equal(provider.CanonicalData, restored.Provider.CanonicalData);
        Assert.Equal("cs_test_1", restored.SessionReference);
        Assert.Equal(purchases.Length, restored.Purchases.Count);
        Assert.All(purchases, expected => Assert.Contains(restored.Purchases, actual => actual.OrganizationId == expected.OrganizationId &&
            actual.ModuleCode == expected.ModuleCode && actual.Seats == expected.Seats));
        Assert.Equal(2, restored.BaselineLines.Count);
        Assert.Contains(new CheckoutLine("price_reports", 6), restored.BaselineLines);
        Assert.Contains(new CheckoutLine("price_dashboard", 3), restored.BaselineLines);
        Assert.Equal(2, restored.DesiredLines.Count);
        Assert.Contains(new CheckoutLine("price_reports", 7), restored.DesiredLines);
        Assert.Contains(new CheckoutLine("price_analytics", 2), restored.DesiredLines);
    }

    /// <summary>Restores complete legacy envelopes without upgrading their embedded provider request.</summary>
    [Fact]
    public void Request_RestoresLegacyProviderParameters()
    {
        var (provider, page, purchases, catalog) = Example();
        var providerData = JsonSerializer.Serialize(new
        {
            version = 1,
            accountId = provider.AccountId,
            operationId = provider.OperationId,
            customerReference = provider.CustomerReference,
            subscriptionReference = provider.SubscriptionReference,
            paymentBehavior = "pending_if_incomplete",
            prorationBehavior = "always_invoice",
            items = provider.Items
        });
        var legacy = StripeSubscriptionChangeSubmission.Restore(providerData);
        var request = SubscriptionChangeJournalRequest.Create("cs_test_1", legacy, page, purchases, catalog);
        var restored = SubscriptionChangeJournalRequest.Restore(Entry(legacy, request.CanonicalData));
        Assert.Equal(request.CanonicalData, restored.CanonicalData);
        Assert.Equal(providerData, restored.Provider.CanonicalData);
        Assert.Equal(1, restored.Provider.Version);
        Assert.Null(restored.Provider.OperationMarker);
        Assert.Equal(purchases.Length, restored.Purchases.Count);
    }

    /// <summary>Rejects provider changes that do not exactly match the desired totals and prior items.</summary>
    [Fact]
    public void Request_RejectsChangesInconsistentWithBasisOrAllocation()
    {
        var (provider, page, purchases, catalog) = Example();
        var wrongQuantity = new StripeSubscriptionChangeSubmission(provider.AccountId, provider.OperationId, provider.CustomerReference,
            provider.SubscriptionReference,
            [new("si_reports", null, 8, false), new("si_dashboard", null, null, true), new(null, "price_analytics", 2, false)]);
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create("cs_test_1", wrongQuantity, page, purchases, catalog));
        var missingRemoval = new StripeSubscriptionChangeSubmission(provider.AccountId, provider.OperationId, provider.CustomerReference,
            provider.SubscriptionReference, [new("si_reports", null, 7, false), new(null, "price_analytics", 2, false)]);
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create("cs_test_1", missingRemoval, page, purchases, catalog));
        var drift = page with { Items = [new("si_reports", "price_reports", 7, null, null), page.Items[1]] };
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create("cs_test_1", provider, drift, purchases, catalog));
    }

    /// <summary>Requires a complete, unambiguous basis with explicitly absent pending updates.</summary>
    [Fact]
    public void Request_RejectsUnsafeProviderBasis()
    {
        var (provider, page, purchases, catalog) = Example();
        void Invalid(SubscriptionItemPage value) => Assert.Throws<ArgumentException>(() =>
            SubscriptionChangeJournalRequest.Create("cs_test_1", provider, value, purchases, catalog));
        Invalid(page with { NextCursor = "si_more" });
        Invalid(page with { HasPendingUpdate = null });
        Invalid(page with { HasPendingUpdate = true, PendingUpdateExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        Invalid(page with { Items = [page.Items[0] with { Quantity = null }] });
        Invalid(page with { Items = [page.Items[0], page.Items[0]] });
        Invalid(page with { Items = [page.Items[0], page.Items[1] with { PriceReference = page.Items[0].PriceReference }] });
    }

    /// <summary>Rejects unsupported, inconsistent, duplicated, or noncanonical saved requests.</summary>
    [Fact]
    public void Request_RejectsInvalidPersistedData()
    {
        var (provider, page, purchases, catalog) = Example();
        var data = SubscriptionChangeJournalRequest.Create("cs_test_1", provider, page, purchases, catalog).CanonicalData;
        var invalid = new[]
        {
            "{",
            data + " ",
            data.Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal),
            data.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal),
            data.Replace("\"sessionReference\":\"cs_test_1\"", "\"sessionReference\":\"cs_live_1\"", StringComparison.Ordinal),
            data.Replace("\"Quantity\":6", "\"Quantity\":7", StringComparison.Ordinal),
            data.Replace("\"always_invoice\"", "\"none\"", StringComparison.Ordinal),
            data.Insert(data.Length - 1, ",\"extra\":true")
        };
        foreach (var value in invalid)
            Assert.Throws<InvalidDataException>(() => SubscriptionChangeJournalRequest.Restore(Entry(provider, value)));
    }

    /// <summary>Rejects saved provider requests that conflict with their durable journal-row associations.</summary>
    [Fact]
    public void Request_RejectsConflictingJournalAssociations()
    {
        var (provider, page, purchases, catalog) = Example();
        var data = SubscriptionChangeJournalRequest.Create("cs_test_1", provider, page, purchases, catalog).CanonicalData;
        var entry = Entry(provider, data);
        Assert.Throws<InvalidDataException>(() => SubscriptionChangeJournalRequest.Restore(entry with { BillingAccountId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => SubscriptionChangeJournalRequest.Restore(entry with { OperationId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => SubscriptionChangeJournalRequest.Restore(entry with { SubscriptionReference = "sub_other" }));
    }

    /// <summary>Rejects valid but excessively large allocations before they can exceed the journal limit.</summary>
    [Fact]
    public void Request_RejectsDataExceedingJournalLimit()
    {
        var account = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var modules = Enumerable.Range(0, 20).Select(index => $"m{index:D2}" + new string('\u0001', 97)).ToArray();
        var prices = Enumerable.Range(0, 20).Select(index => $"price_{index:D2}" + new string('p', 235)).ToArray();
        var items = Enumerable.Range(0, 20).Select(index => $"si_{index:D2}" + new string('s', 235)).ToArray();
        var provider = new StripeSubscriptionChangeSubmission(account, Guid.NewGuid(), "cus_test", "sub_test",
            items.Select(item => new SubscriptionChangeItem(item, null, 2, false)));
        var page = new SubscriptionItemPage(items.Select((item, index) => new SubscriptionItemView(item, prices[index], 1, null, null)).ToArray(), null, false);
        var catalog = new CheckoutCatalog(modules.Select((module, index) => new KeyValuePair<string, string>(module, prices[index])),
            new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        var purchases = modules.Select(module => new ModulePurchase(organization, module, 2));
        Assert.Throws<ArgumentException>(() => SubscriptionChangeJournalRequest.Create("cs_test_1", provider, page, purchases, catalog));
    }

    private static SubscriptionChangeJournalEntry Entry(StripeSubscriptionChangeSubmission provider, string data) =>
        new(provider.AccountId, provider.OperationId, provider.SubscriptionReference, data, DateTimeOffset.UtcNow, null, null, null);

    private static (StripeSubscriptionChangeSubmission Provider, SubscriptionItemPage Page, ModulePurchase[] Purchases, CheckoutCatalog Catalog) Example()
    {
        var account = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var provider = new StripeSubscriptionChangeSubmission(account, Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_reports", null, 7, false), new("si_dashboard", null, null, true), new(null, "price_analytics", 2, false)]);
        var page = new SubscriptionItemPage(
        [
            new("si_reports", "price_reports", 6, null, null),
            new("si_dashboard", "price_dashboard", 3, null, null)
        ], null, false);
        ModulePurchase[] purchases = [new(first, "reports", 3), new(second, "reports", 4), new(second, "analytics", 2)];
        var catalog = new CheckoutCatalog(new Dictionary<string, string>
        {
            ["reports"] = "price_reports", ["dashboard"] = "price_dashboard", ["analytics"] = "price_analytics"
        }, new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        return (provider, page, purchases, catalog);
    }
}
