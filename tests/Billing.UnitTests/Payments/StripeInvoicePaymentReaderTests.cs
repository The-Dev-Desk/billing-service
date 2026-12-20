using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests bounded and payer-scoped Stripe invoice-payment queries.</summary>
public sealed class StripeInvoicePaymentReaderTests
{
    private const string Invoice = "{\"id\":\"in_test_1\",\"object\":\"invoice\",\"customer\":\"cus_test_1\",\"livemode\":false}";
    private const string Payment = "{\"id\":\"inpay_test_1\",\"object\":\"invoice_payment\",\"invoice\":\"in_test_1\",\"livemode\":false,\"status\":\"open\",\"currency\":\"usd\",\"amount_requested\":1000,\"amount_paid\":null,\"created\":1700000000,\"payment\":{\"type\":\"payment_intent\",\"payment_intent\":\"pi_test_1\"}}";

    /// <summary>Checks ownership before mapping a bounded paginated allocation.</summary>
    [Fact]
    public async Task List_MapsPaymentAndCursor()
    {
        using var handler = new Handler(Invoice, $"{{\"object\":\"list\",\"has_more\":true,\"data\":[{Payment}]}}");
        var page = await Reader(handler).ListAsync("cus_test_1", "in_test_1", "inpay_prior", CancellationToken.None);
        Assert.Equal(new[] { "/v1/invoices/in_test_1", "/v1/invoice_payments" }, handler.Paths);
        Assert.Contains("invoice=in_test_1", handler.Query);
        Assert.Contains("starting_after=inpay_prior", handler.Query);
        Assert.Contains("limit=25", handler.Query);
        var payment = Assert.Single(page.Payments);
        Assert.Equal("inpay_test_1", payment.Reference);
        Assert.Equal("open", payment.Status);
        Assert.Equal(1000, payment.AmountRequested);
        Assert.Null(payment.AmountPaid);
        Assert.Equal("payment_intent", payment.PaymentType);
        Assert.Equal("pi_test_1", payment.PaymentReference);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), payment.CreatedAt);
        Assert.Equal("inpay_test_1", page.NextCursor);
    }

    /// <summary>Maps other supported payment object types without exposing payment details.</summary>
    /// <param name="type">The provider payment object type.</param>
    /// <param name="reference">The provider payment identifier.</param>
    [Theory]
    [InlineData("charge", "ch_test_1")]
    [InlineData("payment_record", "pr_test_1")]
    public async Task List_MapsSupportedPaymentTypes(string type, string reference)
    {
        var payment = Payment.Replace("\"type\":\"payment_intent\",\"payment_intent\":\"pi_test_1\"",
            $"\"type\":\"{type}\",\"{type}\":\"{reference}\"", StringComparison.Ordinal)
            .Replace("\"amount_paid\":null", "\"amount_paid\":700", StringComparison.Ordinal);
        using var handler = new Handler(Invoice, $"{{\"object\":\"list\",\"has_more\":false,\"data\":[{payment}]}}");
        var result = Assert.Single((await Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None)).Payments);
        Assert.Equal(type, result.PaymentType);
        Assert.Equal(reference, result.PaymentReference);
        Assert.Equal(700, result.AmountPaid);
    }

    /// <summary>Hides an invoice belonging to another payer without listing its payments.</summary>
    [Fact]
    public async Task List_RejectsOtherPayer()
    {
        using var handler = new Handler(Invoice.Replace("cus_test_1", "cus_other", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvoiceAccessException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Hides an invoice that Stripe reports as missing.</summary>
    [Fact]
    public async Task List_HidesMissingInvoice()
    {
        using var handler = new Handler("{\"error\":{\"type\":\"invalid_request_error\",\"code\":\"resource_missing\",\"message\":\"not found\"}}")
        { StatusCode = HttpStatusCode.NotFound };
        await Assert.ThrowsAsync<InvoiceAccessException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects unsafe or ambiguous invoice responses before querying payments.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"in_test_1\"", "\"id\":\"in_other\"")]
    [InlineData(",\"livemode\":false", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    public async Task List_RejectsInvalidInvoice(string original, string replacement)
    {
        using var handler = new Handler(Invoice.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects invalid or cross-invoice provider payment data.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"invoice\":\"in_test_1\"", "\"invoice\":\"in_other\"")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"status\":\"open\"", "\"status\":\"unknown\"")]
    [InlineData("\"amount_requested\":1000,", "")]
    [InlineData("\"amount_paid\":null,", "")]
    [InlineData("\"amount_paid\":null", "\"amount_paid\":-1")]
    [InlineData("\"type\":\"payment_intent\"", "\"type\":\"unknown\"")]
    [InlineData("\"payment_intent\":\"pi_test_1\"", "\"payment_intent\":\"pi_bad/value\"")]
    public async Task List_RejectsInvalidPayment(string original, string replacement)
    {
        var payment = Payment.Replace(original, replacement, StringComparison.Ordinal);
        using var handler = new Handler(Invoice, $"{{\"object\":\"list\",\"has_more\":false,\"data\":[{payment}]}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects pages whose pagination status is missing.</summary>
    [Fact]
    public async Task List_RejectsMissingPaginationFlag()
    {
        using var handler = new Handler(Invoice, $"{{\"object\":\"list\",\"data\":[{Payment}]}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects a provider page that claims more results but contains no cursor.</summary>
    [Fact]
    public async Task List_RejectsEmptyPageWithMoreResults()
    {
        using var handler = new Handler(Invoice, "{\"object\":\"list\",\"has_more\":true,\"data\":[]}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", "in_test_1", null, CancellationToken.None));
    }

    private static StripeInvoicePaymentReader Reader(HttpMessageHandler handler) =>
        new(new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(params string[] responses) : HttpMessageHandler
    {
        private int index;
        public List<string> Paths { get; } = [];
        public string Query { get; private set; } = string.Empty;
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri?.AbsolutePath ?? throw new InvalidOperationException("The request has no path."));
            Query = request.RequestUri.Query;
            if (index >= responses.Length)
                throw new InvalidOperationException("No test response is configured.");
            return Task.FromResult(new HttpResponseMessage(StatusCode) { Content = new StringContent(responses[index++], Encoding.UTF8, "application/json") });
        }
    }
}
