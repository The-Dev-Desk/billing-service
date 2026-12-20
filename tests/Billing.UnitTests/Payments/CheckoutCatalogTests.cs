using Billing.Application.Payments;

namespace Billing.UnitTests.Payments;

/// <summary>Tests the trusted Checkout catalog configuration.</summary>
public sealed class CheckoutCatalogTests
{
    /// <summary>Rejects malformed provider price identifiers before enabling Checkout.</summary>
    /// <param name="price">The invalid configured price.</param>
    [Theory]
    [InlineData("price_")]
    [InlineData("price_bad/value")]
    [InlineData("price_bad value")]
    [InlineData("price-bad")]
    public void Constructor_RejectsMalformedPriceReference(string price)
    {
        Assert.Throws<ArgumentException>(() => new CheckoutCatalog(new Dictionary<string, string> { ["reports"] = price },
            new Uri("https://app.example.test/success"), new Uri("https://app.example.test/cancel")));
    }

    /// <summary>Pages module codes in ordinal order without exposing their provider prices.</summary>
    [Fact]
    public void ListModules_ReturnsBoundedDeterministicPages()
    {
        var codes = Enumerable.Range(0, 25).Select(index => $"module-{index:D2}").ToArray();
        var catalog = new CheckoutCatalog(codes.Reverse().Select(code => new KeyValuePair<string, string>(code, $"price_{code.Replace('-', '_')}")),
            new Uri("https://app.example.test/success"), new Uri("https://app.example.test/cancel"));
        var first = catalog.ListModules(null);
        Assert.Equal(codes.Take(20), first.ModuleCodes);
        Assert.Equal(codes[19], first.NextCursor);
        var second = catalog.ListModules(first.NextCursor);
        Assert.Equal(codes.Skip(20), second.ModuleCodes);
        Assert.Null(second.NextCursor);
        var exact = new CheckoutCatalog(codes.Take(20).Select(code => new KeyValuePair<string, string>(code, $"price_{code.Replace('-', '_')}")),
            new Uri("https://app.example.test/success"), new Uri("https://app.example.test/cancel"));
        Assert.Null(exact.ListModules(null).NextCursor);
        Assert.Empty(catalog.ListModules("z").ModuleCodes);
        Assert.Throws<ArgumentException>(() => catalog.ListModules(string.Empty));
        Assert.Throws<ArgumentException>(() => catalog.ListModules(" leading"));
        Assert.Throws<ArgumentException>(() => catalog.ListModules(new string('x', 101)));
    }
}
