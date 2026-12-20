using System.Net;
using System.Text;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests Stripe refund and charge validation for reconciliation.</summary>
public sealed class StripeRefundStateSourceTests
{
    private const string Refund = "{\"id\":\"re_test_1\",\"object\":\"refund\",\"charge\":\"ch_test_1\",\"payment_intent\":\"pi_test_1\",\"customer\":\"cus_test_1\",\"status\":\"succeeded\",\"currency\":\"usd\",\"amount\":500,\"created\":1700000000}";
    private const string Charge = "{\"id\":\"ch_test_1\",\"object\":\"charge\",\"customer\":\"cus_test_1\",\"payment_intent\":\"pi_test_1\",\"livemode\":false,\"currency\":\"usd\"}";

    /// <summary>Resolves the refund's customer from its matching test-mode charge.</summary>
    [Fact]
    public async Task Get_MapsRefundAndCharge()
    {
        using var handler = new RecordingHandler(Refund, Charge);
        var state = await Source(handler).GetAsync("re_test_1", CancellationToken.None);
        Assert.Equal(new[] { "/v1/refunds/re_test_1", "/v1/charges/ch_test_1" }, handler.Paths);
        Assert.Equal("re_test_1", state.Reference);
        Assert.Equal("cus_test_1", state.CustomerReference);
        Assert.Equal("ch_test_1", state.ChargeReference);
        Assert.Equal("pi_test_1", state.PaymentIntentReference);
        Assert.Equal("succeeded", state.Status);
        Assert.Equal("usd", state.Currency);
        Assert.Equal(500, state.Amount);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), state.CreatedAt);
    }

    /// <summary>Accepts a legacy charge without a PaymentIntent or refund customer field.</summary>
    [Fact]
    public async Task Get_AllowsAbsentOptionalAssociations()
    {
        var refund = Refund.Replace("\"payment_intent\":\"pi_test_1\",", "", StringComparison.Ordinal)
            .Replace("\"customer\":\"cus_test_1\",", "", StringComparison.Ordinal);
        var charge = Charge.Replace("\"payment_intent\":\"pi_test_1\",", "", StringComparison.Ordinal);
        using var handler = new RecordingHandler(refund, charge);
        var state = await Source(handler).GetAsync("re_test_1", CancellationToken.None);
        Assert.Null(state.PaymentIntentReference);
        Assert.Equal("cus_test_1", state.CustomerReference);
    }

    /// <summary>Rejects malformed refunds before requesting a charge.</summary>
    /// <param name="original">The valid JSON field to replace.</param>
    /// <param name="replacement">The invalid JSON field.</param>
    [Theory]
    [InlineData("\"id\":\"re_test_1\"", "\"id\":\"re_other\"")]
    [InlineData("\"charge\":\"ch_test_1\",", "")]
    [InlineData("\"charge\":\"ch_test_1\"", "\"charge\":\"pi_wrong\"")]
    [InlineData("\"payment_intent\":\"pi_test_1\"", "\"payment_intent\":\"pi_bad/value\"")]
    [InlineData("\"status\":\"succeeded\"", "\"status\":\"unknown\"")]
    [InlineData("\"currency\":\"usd\"", "\"currency\":\" \"")]
    [InlineData("\"amount\":500,", "")]
    [InlineData("\"amount\":500", "\"amount\":-1")]
    [InlineData(",\"created\":1700000000", "")]
    [InlineData("\"created\":1700000000", "\"created\":253402300800")]
    public async Task Get_RejectsInvalidRefund(string original, string replacement)
    {
        using var handler = new RecordingHandler(Refund.Replace(original, replacement, StringComparison.Ordinal), Charge);
        await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).GetAsync("re_test_1", CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects mismatched, live, or incomplete charge associations.</summary>
    /// <param name="original">The valid JSON field to replace.</param>
    /// <param name="replacement">The invalid JSON field.</param>
    [Theory]
    [InlineData("\"id\":\"ch_test_1\"", "\"id\":\"ch_other\"")]
    [InlineData("\"customer\":\"cus_test_1\",", "")]
    [InlineData("\"customer\":\"cus_test_1\"", "\"customer\":\"cus_other\"")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"currency\":\"usd\"", "\"currency\":\"eur\"")]
    [InlineData("\"payment_intent\":\"pi_test_1\"", "\"payment_intent\":\"pi_other\"")]
    public async Task Get_RejectsInvalidCharge(string original, string replacement)
    {
        using var handler = new RecordingHandler(Refund, Charge.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).GetAsync("re_test_1", CancellationToken.None));
        Assert.Equal(2, handler.Paths.Count);
    }

    /// <summary>Rejects an invalid refund identifier before contacting Stripe.</summary>
    [Fact]
    public async Task Get_RejectsInvalidReference()
    {
        using var handler = new RecordingHandler(Refund);
        await Assert.ThrowsAsync<ArgumentException>(() => Source(handler).GetAsync("re_bad/value", CancellationToken.None));
        Assert.Empty(handler.Paths);
    }

    private static StripeRefundStateSource Source(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeRefundStateSource(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private sealed class RecordingHandler(params string[] responses) : HttpMessageHandler
    {
        private int index;
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri?.AbsolutePath ?? throw new InvalidOperationException("The request has no path."));
            if (index >= responses.Length)
                throw new InvalidOperationException("No test response is configured.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responses[index++], Encoding.UTF8, "application/json")
            });
        }
    }
}
