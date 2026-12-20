using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises non-mutating Stripe subscription change previews.</summary>
public sealed class StripeSubscriptionChangePreviewSourceTests
{
    private const string Preview = "{\"id\":\"upcoming_in_test\",\"object\":\"invoice\",\"customer\":\"cus_test\",\"livemode\":false,\"currency\":\"usd\",\"amount_due\":1200,\"total\":-100,\"parent\":{\"type\":\"subscription_details\",\"subscription_details\":{\"subscription\":\"sub_test\"}}}";

    /// <summary>Sends item changes only to the invoice preview endpoint and maps the resulting estimate.</summary>
    [Fact]
    public async Task Preview_SendsProposedChangesWithoutMutatingSubscription()
    {
        using var handler = new Handler(Preview);
        var source = Source(handler);
        var result = await source.PreviewAsync("cus_test", "sub_test",
        [
            new SubscriptionChangeItem("si_old", null, 4, false),
            new SubscriptionChangeItem("si_remove", null, null, true),
            new SubscriptionChangeItem(null, "price_new", 3, false)
        ], CancellationToken.None);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/v1/invoices/create_preview", handler.Path);
        Assert.Contains("customer=cus_test", handler.Body);
        Assert.Contains("subscription=sub_test", handler.Body);
        Assert.Contains("subscription_details[proration_behavior]=create_prorations", handler.Body);
        Assert.Contains("subscription_details[items][0][id]=si_old", handler.Body);
        Assert.Contains("subscription_details[items][0][quantity]=4", handler.Body);
        Assert.Contains("subscription_details[items][1][deleted]=true", handler.Body);
        Assert.Contains("subscription_details[items][2][price]=price_new", handler.Body);
        Assert.Equal("sub_test", result.SubscriptionReference);
        Assert.Equal("usd", result.Currency);
        Assert.Equal(1200, result.AmountDue);
        Assert.Equal(-100, result.Total);
    }

    /// <summary>Rejects unsafe or incomplete provider invoice previews.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"customer\":\"cus_test\"", "\"customer\":\"cus_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData(",\"livemode\":false", "")]
    [InlineData("\"subscription\":\"sub_test\"", "\"subscription\":\"sub_other\"")]
    [InlineData("\"amount_due\":1200", "\"amount_due\":-1")]
    [InlineData(",\"total\":-100", "")]
    public async Task Preview_RejectsInvalidProviderData(string original, string replacement)
    {
        using var handler = new Handler(Preview.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).PreviewAsync("cus_test", "sub_test",
            [new SubscriptionChangeItem("si_old", null, 2, false)], CancellationToken.None));
    }

    /// <summary>Rejects ambiguous item changes before making any provider request.</summary>
    [Fact]
    public async Task Preview_RejectsAmbiguousChanges()
    {
        using var handler = new Handler(Preview);
        await Assert.ThrowsAsync<ArgumentException>(() => Source(handler).PreviewAsync("cus_test", "sub_test",
            [new SubscriptionChangeItem("si_old", "price_new", 2, false)], CancellationToken.None));
        Assert.Null(handler.Path);
    }

    private static StripeSubscriptionChangePreviewSource Source(HttpMessageHandler handler) => new(
        new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)), TimeProvider.System);

    private sealed class Handler(string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string Body { get; private set; } = string.Empty;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Body = Uri.UnescapeDataString(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
