using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises bounded, unexposed Stripe invoice-line observations.</summary>
public sealed class StripeSeatInvoiceLineSourceTests
{
    private const string Invoice = """
        {"id":"in_test","object":"invoice","customer":"cus_test","livemode":false,"status":"paid",
         "currency":"usd","amount_due":1000,"amount_paid":1000,"created":1700000000,
         "parent":{"type":"subscription_details","subscription_details":{"subscription":"sub_test"}}}
        """;

    private const string Line = """
        {"id":"il_test","object":"line_item","invoice":"in_test","livemode":false,"amount":-200,
         "quantity":1,"quantity_decimal":"1","period":{"start":1700000000,"end":1700000100},
         "parent":{"type":"subscription_item_details","subscription_item_details":{"invoice_item":null,
         "subscription":"sub_test","subscription_item":"si_test","proration":true}},
         "pricing":{"type":"price_details","price_details":{"price":"price_test"}}}
        """;

    /// <summary>Reads an owned invoice and preserves the signed line evidence without granting access.</summary>
    [Fact]
    public async Task Get_ReadsOwnedCompleteInvoiceLines()
    {
        using var handler = new Handler(Invoice, Page(Line));
        var result = await Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None);
        Assert.Equal(new[] { "/v1/invoices/in_test", "/v1/invoices/in_test/lines" }, handler.Paths);
        Assert.Contains("limit=100", handler.LastQuery, StringComparison.Ordinal);
        Assert.Equal("paid", result.Invoice.Status);
        Assert.False(result.HasOtherLines);
        var line = Assert.Single(result.Lines);
        Assert.Equal("il_test", line.Reference);
        Assert.Equal("si_test", line.ItemReference);
        Assert.Null(line.InvoiceItemReference);
        Assert.Equal("price_test", line.PriceReference);
        Assert.Equal(1, line.Quantity);
        Assert.Equal(-200, line.Amount);
        Assert.True(line.IsProration);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), line.PeriodStart);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000100), line.PeriodEnd);
    }

    /// <summary>Retains explicit invoice-item origins and flags separate invoice-item lines.</summary>
    [Fact]
    public async Task Get_PreservesOtherLineOrigins()
    {
        var originated = Line.Replace("\"invoice_item\":null", "\"invoice_item\":\"ii_test\"", StringComparison.Ordinal);
        const string other = """
            {"id":"il_other","object":"line_item","invoice":"in_test","livemode":false,
             "parent":{"type":"invoice_item_details","invoice_item_details":{}}}
            """;
        using var handler = new Handler(Invoice, Page($"{originated},{other}"));
        var result = await Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None);
        Assert.True(result.HasOtherLines);
        Assert.Equal("ii_test", Assert.Single(result.Lines).InvoiceItemReference);
    }

    /// <summary>Rejects invoices that do not belong to the requested customer or subscription.</summary>
    /// <param name="original">A valid invoice field.</param>
    /// <param name="replacement">The conflicting invoice field.</param>
    [Theory]
    [InlineData("\"id\":\"in_test\"", "\"id\":\"in_other\"")]
    [InlineData("\"subscription\":\"sub_test\"", "\"subscription\":\"sub_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    public async Task Get_RejectsConflictingInvoice(string original, string replacement)
    {
        using var handler = new Handler(Invoice.Replace(original, replacement, StringComparison.Ordinal), Page(Line));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Does not read lines for another customer's invoice.</summary>
    [Fact]
    public async Task Get_RejectsAnotherCustomer()
    {
        using var handler = new Handler(Invoice, Page(Line));
        await Assert.ThrowsAsync<InvoiceAccessException>(() => Source(handler).GetAsync("cus_other", "sub_test", "in_test", CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Fails rather than treating an incomplete page as the full invoice.</summary>
    /// <param name="page">The incomplete line response.</param>
    [Theory]
    [InlineData("{\"object\":\"list\",\"has_more\":true,\"data\":[]}")]
    [InlineData("{\"object\":\"list\",\"data\":[]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":false}")]
    public async Task Get_RejectsIncompletePage(string page)
    {
        using var handler = new Handler(Invoice, page);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Rejects responses exceeding the requested maximum even if Stripe reports no further page.</summary>
    [Fact]
    public async Task Get_RejectsOversizedPage()
    {
        using var handler = new Handler(Invoice, Page(string.Join(',', Enumerable.Repeat(Line, 101))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Rejects malformed, ambiguous, or conflicting subscription-line data.</summary>
    /// <param name="original">A valid line field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"il_test\"", "\"id\":\"bad\"")]
    [InlineData("\"object\":\"line_item\"", "\"object\":\"other\"")]
    [InlineData("\"invoice\":\"in_test\"", "\"invoice\":\"in_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"type\":\"subscription_item_details\"", "\"type\":\"unknown\"")]
    [InlineData("\"subscription\":\"sub_test\"", "\"subscription\":\"sub_other\"")]
    [InlineData("\"invoice_item\":null,", "")]
    [InlineData("\"invoice_item\":null", "\"invoice_item\":\"wrong\"")]
    [InlineData("\"subscription_item\":\"si_test\"", "\"subscription_item\":\"wrong\"")]
    [InlineData("\"price\":\"price_test\"", "\"price\":\"wrong\"")]
    [InlineData("\"quantity_decimal\":\"1\"", "\"quantity_decimal\":\"1.5\"")]
    [InlineData("\"quantity_decimal\":\"1\"", "\"quantity_decimal\":\"2\"")]
    [InlineData("\"quantity\":1", "\"quantity\":-1")]
    [InlineData("\"amount\":-200,", "")]
    [InlineData("\"end\":1700000100", "\"end\":1600000000")]
    [InlineData(",\"proration\":true", "")]
    public async Task Get_RejectsInvalidLine(string original, string replacement)
    {
        using var handler = new Handler(Invoice, Page(Line.Replace(original, replacement, StringComparison.Ordinal)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Rejects repeated line identifiers instead of double-counting them.</summary>
    [Fact]
    public async Task Get_RejectsDuplicateLines()
    {
        using var handler = new Handler(Invoice, Page($"{Line},{Line}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Propagates caller cancellation while the line request is in flight.</summary>
    [Fact]
    public async Task Get_PropagatesCancellationDuringLineRead()
    {
        using var handler = new BlockingLineHandler();
        using var cancellation = new CancellationTokenSource();
        var operation = Source(handler).GetAsync("cus_test", "sub_test", "in_test", cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    /// <summary>Rejects a live key for the experimental source.</summary>
    [Fact]
    public void Constructor_RejectsLiveKey()
    {
        Assert.Throws<InvalidOperationException>(() => new StripeSeatInvoiceLineSource(new StripeClient("sk_live_not_a_real_key")));
    }

    private static string Page(string lines) => $$"""{"object":"list","has_more":false,"data":[{{lines}}]}""";

    private static StripeSeatInvoiceLineSource Source(HttpMessageHandler handler) => new(
        new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(string invoice, string page) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public string? LastQuery { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            LastQuery = request.RequestUri.Query;
            var response = Paths.Count == 1 ? invoice : page;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class BlockingLineHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/lines", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Invoice, Encoding.UTF8, "application/json") };
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The simulated provider request unexpectedly continued.");
        }
    }
}
