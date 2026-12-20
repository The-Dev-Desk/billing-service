using System.Net;
using System.Text;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests the Stripe dispute and charge reconciliation adapter.</summary>
public sealed class StripeDisputeStateSourceTests
{
    private const string Dispute = "{\"id\":\"du_test_1\",\"object\":\"dispute\",\"charge\":\"ch_test_1\",\"payment_intent\":\"pi_test_1\",\"livemode\":false,\"status\":\"needs_response\",\"currency\":\"eur\",\"amount\":500,\"created\":1700000000,\"evidence_details\":{\"due_by\":1701000000}}";
    private const string Charge = "{\"id\":\"ch_test_1\",\"object\":\"charge\",\"customer\":\"cus_test_1\",\"payment_intent\":\"pi_test_1\",\"livemode\":false,\"currency\":\"usd\"}";

    /// <summary>Preserves the provider's distinct deadline representations and permits different charge currency.</summary>
    /// <param name="due">The JSON deadline.</param>
    /// <param name="expected">The expected deadline in seconds.</param>
    [Theory]
    [InlineData("null", null)]
    [InlineData("0", 0L)]
    [InlineData("1701000000", 1701000000L)]
    public async Task Get_PreservesDeadline(string due, long? expected)
    {
        using var handler = new RecordingHandler(Dispute.Replace("1701000000", due, StringComparison.Ordinal), Charge);
        var state = await Source(handler).GetAsync("du_test_1", CancellationToken.None);
        Assert.Equal(new[] { "/v1/disputes/du_test_1", "/v1/charges/ch_test_1" }, handler.Paths);
        Assert.Equal("cus_test_1", state.CustomerReference);
        Assert.Equal("ch_test_1", state.ChargeReference);
        Assert.Equal("pi_test_1", state.PaymentIntentReference);
        Assert.Equal("eur", state.Currency);
        Assert.Equal(500, state.Amount);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), state.CreatedAt);
        Assert.Equal(expected, state.EvidenceDueUnixSeconds);
    }

    /// <summary>Rejects invalid disputes before charge lookup.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"du_test_1\"", "\"id\":\"du_other\"")]
    [InlineData("\"charge\":\"ch_test_1\",", "")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"amount\":500,", "")]
    [InlineData("\"created\":1700000000,", "")]
    [InlineData("\"due_by\":1701000000", "\"other\":1")]
    [InlineData("\"due_by\":1701000000", "\"due_by\":253402300800")]
    public async Task Get_RejectsInvalidDispute(string original, string replacement)
    {
        using var handler = new RecordingHandler(Dispute.Replace(original, replacement, StringComparison.Ordinal), Charge);
        await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).GetAsync("du_test_1", CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects live or mismatched charge associations.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"ch_test_1\"", "\"id\":\"ch_other\"")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"customer\":\"cus_test_1\",", "")]
    [InlineData("\"payment_intent\":\"pi_test_1\"", "\"payment_intent\":\"pi_other\"")]
    public async Task Get_RejectsInvalidCharge(string original, string replacement)
    {
        using var handler = new RecordingHandler(Dispute, Charge.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => Source(handler).GetAsync("du_test_1", CancellationToken.None));
        Assert.Equal(2, handler.Paths.Count);
    }

    private static StripeDisputeStateSource Source(HttpMessageHandler handler) =>
        new(new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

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
