using Billing.Domain.Subscriptions;

namespace Billing.UnitTests.Subscriptions;

/// <summary>Tests proposed subscription purchases.</summary>
public sealed class CheckoutDraftTests
{
    /// <summary>Rejects missing organizations, module codes, and nonpositive seat counts.</summary>
    [Fact]
    public void ModulePurchase_RejectsInvalidInputs()
    {
        var organizationId = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => new ModulePurchase(Guid.Empty, "reports", 1));
        Assert.Throws<ArgumentException>(() => new ModulePurchase(organizationId, " ", 1));
        Assert.Throws<ArgumentException>(() => new ModulePurchase(organizationId, " reports ", 1));
        Assert.Throws<ArgumentException>(() => new ModulePurchase(organizationId, new string('a', 101), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModulePurchase(organizationId, "reports", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModulePurchase(organizationId, "reports", -1));
    }

    /// <summary>Allows the same module to be purchased separately for two organizations.</summary>
    [Fact]
    public void CheckoutDraft_AcceptsDistinctOrganizations()
    {
        var accountId = Guid.NewGuid();
        var first = new ModulePurchase(Guid.NewGuid(), "reports", 2);
        var second = new ModulePurchase(Guid.NewGuid(), "reports", 3);

        var draft = new CheckoutDraft(accountId, [first, second]);

        Assert.Equal(accountId, draft.BillingAccountId);
        Assert.Equal(new[] { first, second }, draft.Items);
    }

    /// <summary>Rejects duplicate organization and module entries.</summary>
    [Fact]
    public void CheckoutDraft_RejectsDuplicateOrganizationAndModule()
    {
        var organizationId = Guid.NewGuid();
        var purchases = new[]
        {
            new ModulePurchase(organizationId, "reports", 1),
            new ModulePurchase(organizationId, "reports", 2)
        };

        Assert.Throws<ArgumentException>(() => new CheckoutDraft(Guid.NewGuid(), purchases));
    }

    /// <summary>Enforces the checkout item boundary and requires a billing account.</summary>
    [Fact]
    public void CheckoutDraft_EnforcesBoundaries()
    {
        var purchases = Enumerable.Range(0, CheckoutDraft.MaximumItems + 1)
            .Select(_ => new ModulePurchase(Guid.NewGuid(), "reports", 1)).ToArray();

        Assert.Throws<ArgumentException>(() => new CheckoutDraft(Guid.Empty, purchases.Take(1)));
        Assert.Throws<ArgumentNullException>(() => new CheckoutDraft(Guid.NewGuid(), null!));
        Assert.Throws<ArgumentException>(() => new CheckoutDraft(Guid.NewGuid(), []));
        Assert.Throws<ArgumentException>(() => new CheckoutDraft(Guid.NewGuid(), purchases));
        Assert.Equal(CheckoutDraft.MaximumItems, new CheckoutDraft(Guid.NewGuid(), purchases.Take(CheckoutDraft.MaximumItems)).Items.Count);
    }

    /// <summary>Prevents callers from mutating a draft through the original collection.</summary>
    [Fact]
    public void CheckoutDraft_CopiesPurchases()
    {
        var first = new ModulePurchase(Guid.NewGuid(), "reports", 1);
        var second = new ModulePurchase(Guid.NewGuid(), "reports", 2);
        var purchases = new[] { first };
        var draft = new CheckoutDraft(Guid.NewGuid(), purchases);

        purchases[0] = second;

        Assert.Same(first, Assert.Single(draft.Items));
        Assert.Throws<NotSupportedException>(() => ((IList<ModulePurchase>)draft.Items).Add(second));
    }
}
