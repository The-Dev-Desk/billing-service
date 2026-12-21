using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises the unexposed provider billing-state observation.</summary>
public sealed class StripeSeatBillingStateSourceTests
{
    private const string Response = """
        {"id":"sub_test","object":"subscription","customer":"cus_test","livemode":false,"status":"active",
         "cancel_at_period_end":false,"pending_update":null,
         "items":{"object":"list","has_more":false,"data":[{"id":"si_test","object":"subscription_item","quantity":2,"price":{"id":"price_test","object":"price"}}]},
         "latest_invoice":{"id":"in_test","object":"invoice","customer":"cus_test","livemode":false,"status":"paid",
         "currency":"usd","amount_due":1000,"amount_paid":1000,"created":1700000000,
         "parent":{"type":"subscription_details","subscription_details":{"subscription":"sub_test"}}}}
        """;

    /// <summary>Reads the requested subscription and expanded invoice without performing mutations.</summary>
    [Fact]
    public async Task Get_ReadsOwnedSubscriptionAndInvoice()
    {
        using var handler = new Handler(Response);
        var state = await Source(handler).GetAsync("cus_test", "sub_test", CancellationToken.None);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("/v1/subscriptions/sub_test", handler.Path);
        Assert.Contains("expand[0]=latest_invoice", handler.Query, StringComparison.Ordinal);
        Assert.Equal("active", state.Subscription.Status);
        Assert.False(state.Subscription.ItemsHaveMore);
        Assert.Equal(2, Assert.Single(state.Subscription.Items).Quantity);
        Assert.False(state.Subscription.HasPendingUpdate);
        Assert.NotNull(state.LatestInvoice);
        Assert.Equal("paid", state.LatestInvoice.Status);
        Assert.Equal("sub_test", state.LatestInvoice.SubscriptionReference);
    }

    /// <summary>Preserves an explicitly absent invoice rather than interpreting it as payment.</summary>
    [Fact]
    public async Task Get_PreservesExplicitlyAbsentInvoice()
    {
        var json = Response[..Response.IndexOf("\"latest_invoice\":", StringComparison.Ordinal)] + "\"latest_invoice\":null}";
        using var handler = new Handler(json);
        var state = await Source(handler).GetAsync("cus_test", "sub_test", CancellationToken.None);
        Assert.Null(state.LatestInvoice);
    }

    /// <summary>Preserves non-active status and incomplete item data without granting access.</summary>
    /// <param name="status">The provider subscription status.</param>
    [Theory]
    [InlineData("canceled")]
    [InlineData("past_due")]
    public async Task Get_PreservesNonActiveAndIncompleteState(string status)
    {
        var json = Response.Replace("\"status\":\"active\"", $"\"status\":\"{status}\"", StringComparison.Ordinal)
            .Replace("\"has_more\":false", "\"has_more\":true", StringComparison.Ordinal)
            .Replace("\"pending_update\":null,", "", StringComparison.Ordinal);
        using var handler = new Handler(json);
        var state = await Source(handler).GetAsync("cus_test", "sub_test", CancellationToken.None);
        Assert.Equal(status, state.Subscription.Status);
        Assert.True(state.Subscription.ItemsHaveMore);
        Assert.Null(state.Subscription.HasPendingUpdate);
        Assert.Equal("paid", state.LatestInvoice?.Status);
    }

    /// <summary>Fails closed when Stripe omits the latest invoice or does not expand it.</summary>
    /// <param name="field">The incomplete latest-invoice field.</param>
    [Theory]
    [InlineData("")]
    [InlineData(",\"latest_invoice\":\"in_test\"")]
    public async Task Get_RejectsMissingOrUnexpandedInvoice(string field)
    {
        var index = Response.IndexOf("\"latest_invoice\":", StringComparison.Ordinal);
        Assert.True(index >= 0);
        var json = Response[..index].TrimEnd().TrimEnd(',') + field + "}";
        using var handler = new Handler(json);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", CancellationToken.None));
    }

    /// <summary>Rejects missing, unexpanded, live, or conflicting provider evidence.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"sub_test\"", "\"id\":\"sub_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"customer\":\"cus_test\",\"livemode\":false,\"status\":\"paid\"", "\"customer\":\"cus_other\",\"livemode\":false,\"status\":\"paid\"")]
    [InlineData("\"livemode\":false,\"status\":\"paid\"", "\"livemode\":true,\"status\":\"paid\"")]
    [InlineData("\"subscription\":\"sub_test\"", "\"subscription\":\"sub_other\"")]
    [InlineData("\"type\":\"subscription_details\"", "\"type\":\"quote_details\"")]
    [InlineData("\"has_more\":false,", "")]
    public async Task Get_RejectsInvalidEvidence(string original, string replacement)
    {
        using var handler = new Handler(Response.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).GetAsync("cus_test", "sub_test", CancellationToken.None));
    }

    /// <summary>Rejects a subscription belonging to another customer.</summary>
    [Fact]
    public async Task Get_RejectsAnotherCustomer()
    {
        using var handler = new Handler(Response);
        await Assert.ThrowsAsync<SubscriptionAccessException>(() => Source(handler).GetAsync("cus_other", "sub_test", CancellationToken.None));
    }

    /// <summary>Does not use a live Stripe key for the experimental source.</summary>
    [Fact]
    public void Constructor_RejectsLiveKey()
    {
        var client = new StripeClient("sk_live_not_a_real_key");
        Assert.Throws<InvalidOperationException>(() => new StripeSeatBillingStateSource(client));
    }

    private static StripeSeatBillingStateSource Source(HttpMessageHandler handler) => new(
        new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? Query { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Query = request.RequestUri?.Query;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
        }
    }
}
