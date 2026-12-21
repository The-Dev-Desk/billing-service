using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises the test-mode correlated invoice reader.</summary>
public sealed class StripeSubscriptionChangeInvoiceSourceTests
{
    private const string Response = """
        {"id":"in_test","object":"invoice","customer":"cus_test","livemode":false,"status":"open",
         "currency":"usd","amount_due":1000,"amount_paid":0,"created":1700000000,
         "hosted_invoice_url":"https://invoice.stripe.com/test",
         "parent":{"type":"subscription_details","subscription_details":{"subscription":"sub_test"}}}
        """;

    /// <summary>Returns Stripe's hosted page only for an open, owned invoice.</summary>
    [Fact]
    public async Task Get_ReturnsOwnedOpenInvoice()
    {
        using var handler = new Handler(Response);
        var result = await Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("/v1/invoices/in_test", handler.Path);
        Assert.Equal("open", result.Status);
        Assert.Equal(new Uri("https://invoice.stripe.com/test"), result.HostedUrl);
    }

    /// <summary>Does not offer the hosted payment URL for an invoice that is no longer open.</summary>
    /// <param name="status">The observed invoice status.</param>
    [Theory]
    [InlineData("paid")]
    [InlineData("void")]
    [InlineData("uncollectible")]
    [InlineData("draft")]
    public async Task Get_DoesNotOfferUrlForOtherStates(string status)
    {
        using var handler = new Handler(Response.Replace("\"status\":\"open\"", $"\"status\":\"{status}\"", StringComparison.Ordinal));
        var result = await Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None);
        Assert.Equal(status, result.Status);
        Assert.Null(result.HostedUrl);
    }

    /// <summary>Returns no URL when Stripe has not provided one.</summary>
    [Fact]
    public async Task Get_PreservesMissingHostedUrl()
    {
        using var handler = new Handler(Response.Replace("\"hosted_invoice_url\":\"https://invoice.stripe.com/test\"", "\"hosted_invoice_url\":null", StringComparison.Ordinal));
        var result = await Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None);
        Assert.Null(result.HostedUrl);
    }

    /// <summary>Rejects provider data that is inconsistent with the correlated event or test environment.</summary>
    /// <param name="original">The valid provider field.</param>
    /// <param name="replacement">The conflicting provider field.</param>
    [Theory]
    [InlineData("\"id\":\"in_test\"", "\"id\":\"in_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"subscription\":\"sub_test\"", "\"subscription\":\"sub_other\"")]
    [InlineData("\"type\":\"subscription_details\"", "\"type\":\"unknown\"")]
    [InlineData("https://invoice.stripe.com/test", "http://invoice.stripe.com/test")]
    public async Task Get_RejectsConflictingProviderData(string original, string replacement)
    {
        using var handler = new Handler(Response.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Does not expose an invoice belonging to another customer.</summary>
    [Fact]
    public async Task Get_RejectsAnotherCustomer()
    {
        using var handler = new Handler(Response);
        await Assert.ThrowsAsync<InvoiceAccessException>(() => Source(handler).GetAsync("cus_other", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Maps Stripe's missing-resource response to a non-disclosing access error.</summary>
    [Fact]
    public async Task Get_MapsMissingInvoice()
    {
        using var handler = new Handler("""{"error":{"type":"invalid_request_error","code":"resource_missing","message":"Missing"}}""", HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<InvoiceAccessException>(() => Source(handler).GetAsync("cus_test", "sub_test", "in_test", CancellationToken.None));
    }

    /// <summary>Rejects malformed references without contacting Stripe.</summary>
    /// <param name="customer">The provider customer reference.</param>
    /// <param name="subscription">The provider subscription reference.</param>
    /// <param name="invoice">The provider invoice reference.</param>
    [Theory]
    [InlineData("bad", "sub_test", "in_test")]
    [InlineData("cus_test", "bad", "in_test")]
    [InlineData("cus_test", "sub_test", "bad")]
    public async Task Get_RejectsInvalidReferences(string customer, string subscription, string invoice)
    {
        using var handler = new Handler(Response);
        await Assert.ThrowsAsync<ArgumentException>(() => Source(handler).GetAsync(customer, subscription, invoice, CancellationToken.None));
        Assert.Null(handler.Method);
    }

    /// <summary>Propagates caller cancellation while Stripe is responding.</summary>
    [Fact]
    public async Task Get_PropagatesCancellation()
    {
        using var handler = new BlockingHandler();
        using var cancellation = new CancellationTokenSource();
        var operation = Source(handler).GetAsync("cus_test", "sub_test", "in_test", cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    /// <summary>Rejects a live-mode Stripe client.</summary>
    [Fact]
    public void Constructor_RejectsLiveClient() =>
        Assert.Throws<InvalidOperationException>(() => new StripeSubscriptionChangeInvoiceSource(new StripeClient("sk_live_not_a_real_key")));

    private static StripeSubscriptionChangeInvoiceSource Source(HttpMessageHandler handler) => new(
        new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The blocked request completed unexpectedly.");
        }
    }
}
