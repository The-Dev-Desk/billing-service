using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests the provider-side safety checks for Checkout replacement.</summary>
public sealed class StripeCheckoutReplacementValidatorTests
{
    private const string Session = "{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"mode\":\"subscription\",\"livemode\":false,\"status\":\"expired\",\"payment_status\":\"unpaid\",\"subscription\":null,\"after_expiration\":null}";

    /// <summary>Allows only an expired unpaid session without a subscription or recovery path.</summary>
    /// <param name="afterExpiration">The provider recovery field.</param>
    [Theory]
    [InlineData("null")]
    [InlineData("{\"recovery\":null}")]
    [InlineData("{\"recovery\":{\"enabled\":false}}")]
    public async Task EnsureReplaceable_AcceptsSafeSession(string afterExpiration)
    {
        using var handler = new Handler(Session.Replace("\"after_expiration\":null", $"\"after_expiration\":{afterExpiration}", StringComparison.Ordinal));
        await Source(handler).EnsureReplaceableAsync("cs_test_1", "cus_test_1", CancellationToken.None);
        Assert.Equal("/v1/checkout/sessions/cs_test_1", handler.Path);
    }

    /// <summary>Rejects sessions that could have completed or could be recovered.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The unsafe field.</param>
    [Theory]
    [InlineData("\"status\":\"expired\"", "\"status\":\"open\"")]
    [InlineData("\"status\":\"expired\"", "\"status\":\"complete\"")]
    [InlineData("\"payment_status\":\"unpaid\"", "\"payment_status\":\"paid\"")]
    [InlineData("\"subscription\":null", "\"subscription\":\"sub_test_1\"")]
    [InlineData("\"after_expiration\":null", "\"after_expiration\":{\"recovery\":{\"enabled\":true}}")]
    [InlineData("\"after_expiration\":null", "\"after_expiration\":{\"recovery\":{\"enabled\":false,\"url\":\"https://checkout.stripe.com/recover\"}}")]
    [InlineData("\"after_expiration\":null", "\"after_expiration\":{}")]
    [InlineData("\"after_expiration\":null", "\"after_expiration\":{\"recovery\":{}}")]
    public async Task EnsureReplaceable_RejectsUnsafeSession(string original, string replacement)
    {
        using var handler = new Handler(Session.Replace(original, replacement, StringComparison.Ordinal));
        var error = await Assert.ThrowsAsync<PaymentOperationException>(() => Source(handler).EnsureReplaceableAsync("cs_test_1", "cus_test_1", CancellationToken.None));
        Assert.Equal(ExternalOperationClaimStatus.Conflict, error.Status);
    }

    /// <summary>Rejects mismatched, live or incomplete session responses.</summary>
    /// <param name="original">The valid field.</param>
    /// <param name="replacement">The invalid field.</param>
    [Theory]
    [InlineData("\"id\":\"cs_test_1\"", "\"id\":\"cs_test_other\"")]
    [InlineData("\"customer\":\"cus_test_1\"", "\"customer\":\"cus_other\"")]
    [InlineData("\"mode\":\"subscription\"", "\"mode\":\"payment\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"subscription\":null,", "")]
    [InlineData(",\"after_expiration\":null", "")]
    public async Task EnsureReplaceable_RejectsInvalidSession(string original, string replacement)
    {
        using var handler = new Handler(Session.Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Source(handler).EnsureReplaceableAsync("cs_test_1", "cus_test_1", CancellationToken.None));
    }

    private static StripeCheckoutReplacementValidator Source(HttpMessageHandler handler) =>
        new(new StripeClient("sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(string response) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
        }
    }
}
