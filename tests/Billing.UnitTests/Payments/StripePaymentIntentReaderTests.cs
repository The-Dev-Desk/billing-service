using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests the Stripe payment intent reader's ownership, mode, and response validation.</summary>
public sealed class StripePaymentIntentReaderTests
{
    private const string ValidIntent = "\"id\":\"pi_test_1\",\"object\":\"payment_intent\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"succeeded\",\"currency\":\"usd\",\"amount\":1200,\"amount_received\":1000,\"created\":1700000000";

    /// <summary>Maps a customer-scoped page and forwards its cursor.</summary>
    [Fact]
    public async Task List_MapsPaymentIntentPage()
    {
        using var handler = new RecordingHandler($"{{\"object\":\"list\",\"has_more\":true,\"data\":[{{{ValidIntent}}}]}}");
        var page = await Reader(handler).ListAsync("cus_test_1", "pi_prior", CancellationToken.None);

        Assert.Equal("/v1/payment_intents", handler.Path);
        Assert.Contains("customer=cus_test_1", handler.Query);
        Assert.Contains("starting_after=pi_prior", handler.Query);
        Assert.Contains("limit=25", handler.Query);
        Assert.Equal(new PaymentIntentView("pi_test_1", "succeeded", "usd", 1200, 1000,
            DateTimeOffset.FromUnixTimeSeconds(1700000000)), Assert.Single(page.PaymentIntents));
        Assert.Equal("pi_test_1", page.NextCursor);
    }

    /// <summary>Returns an empty page without a continuation cursor when no intents exist.</summary>
    [Fact]
    public async Task List_MapsEmptyFinalPage()
    {
        using var handler = new RecordingHandler("{\"object\":\"list\",\"has_more\":false,\"data\":[]}");
        var page = await Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None);
        Assert.Empty(page.PaymentIntents);
        Assert.Null(page.NextCursor);
    }

    /// <summary>Rejects an entire page when any returned intent belongs to live mode.</summary>
    [Fact]
    public async Task List_RejectsMixedModePage()
    {
        var live = ValidIntent.Replace("\"id\":\"pi_test_1\"", "\"id\":\"pi_live_2\"", StringComparison.Ordinal)
            .Replace("\"livemode\":false", "\"livemode\":true", StringComparison.Ordinal);
        using var handler = new RecordingHandler($"{{\"object\":\"list\",\"has_more\":false,\"data\":[{{{ValidIntent}}},{{{live}}}]}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects provider records with unsafe mode, ownership, or required fields.</summary>
    /// <param name="original">The valid JSON field to replace.</param>
    /// <param name="replacement">The invalid JSON field.</param>
    [Theory]
    [InlineData("\"customer\":\"cus_test_1\"", "\"customer\":\"cus_other\"")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"id\":\"pi_test_1\"", "\"id\":\"sub_bad\"")]
    [InlineData("\"status\":\"succeeded\"", "\"status\":\" \"")]
    [InlineData("\"currency\":\"usd\"", "\"currency\":\" \"")]
    [InlineData("\"amount\":1200,", "")]
    [InlineData("\"amount\":1200", "\"amount\":-1")]
    [InlineData("\"amount_received\":1000,", "")]
    [InlineData("\"amount_received\":1000", "\"amount_received\":-1")]
    [InlineData(",\"created\":1700000000", "")]
    [InlineData("\"created\":1700000000", "\"created\":253402300800")]
    public async Task List_RejectsInvalidProviderIntent(string original, string replacement)
    {
        var intent = ValidIntent.Replace(original, replacement, StringComparison.Ordinal);
        using var handler = new RecordingHandler($"{{\"object\":\"list\",\"has_more\":false,\"data\":[{{{intent}}}]}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects missing pagination metadata and an incomplete page without a cursor.</summary>
    /// <param name="response">The provider response.</param>
    [Theory]
    [InlineData("{\"object\":\"list\",\"data\":[]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":true,\"data\":[]}")]
    public async Task List_RejectsInvalidPagination(string response)
    {
        using var handler = new RecordingHandler(response);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects malformed payment intent cursors before contacting Stripe.</summary>
    /// <param name="cursor">The invalid cursor.</param>
    [Theory]
    [InlineData("")]
    [InlineData("pi_")]
    [InlineData("in_test_1")]
    [InlineData("pi_bad/value")]
    public async Task List_RejectsInvalidCursor(string cursor)
    {
        using var handler = new RecordingHandler("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => Reader(handler).ListAsync("cus_test_1", cursor, CancellationToken.None));
        Assert.Null(handler.Path);
    }

    /// <summary>Retrieves a current test-mode payment intent with its customer association.</summary>
    [Fact]
    public async Task GetState_MapsCurrentPaymentIntent()
    {
        using var handler = new RecordingHandler($"{{{ValidIntent}}}");
        var state = await StateSource(handler).GetAsync("pi_test_1", CancellationToken.None);
        Assert.Equal("/v1/payment_intents/pi_test_1", handler.Path);
        Assert.Equal("cus_test_1", state.CustomerReference);
        Assert.Equal("succeeded", state.PaymentIntent.Status);
        Assert.Equal(1000, state.PaymentIntent.AmountReceived);
    }

    /// <summary>Rejects a provider state response that cannot be safely associated with the requested test-mode intent.</summary>
    /// <param name="original">The valid JSON field to replace.</param>
    /// <param name="replacement">The invalid JSON field.</param>
    [Theory]
    [InlineData("\"id\":\"pi_test_1\"", "\"id\":\"pi_other\"")]
    [InlineData("\"customer\":\"cus_test_1\",", "")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    public async Task GetState_RejectsInvalidProviderState(string original, string replacement)
    {
        using var handler = new RecordingHandler($"{{{ValidIntent.Replace(original, replacement, StringComparison.Ordinal)}}}");
        await Assert.ThrowsAsync<InvalidDataException>(() => StateSource(handler).GetAsync("pi_test_1", CancellationToken.None));
    }

    private static StripePaymentIntentReader Reader(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripePaymentIntentReader(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripePaymentIntentStateSource StateSource(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripePaymentIntentStateSource(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private sealed class RecordingHandler(string response) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public string Query { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            Query = WebUtility.UrlDecode(request.RequestUri?.Query) ?? string.Empty;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            });
        }
    }
}
