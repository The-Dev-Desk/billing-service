using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Tests Stripe webhook verification without network access.</summary>
public sealed class StripeWebhookVerifierTests
{
    private const string Secret = "whsec_test_not_a_real_secret";

    /// <summary>Accepts a valid signed event in the configured environment.</summary>
    [Fact]
    public void Verify_AcceptsSignedTestEvent()
    {
        var payload = Payload(false);
        var verifier = new StripeWebhookVerifier(Secret, false);

        var result = verifier.Verify(payload, Sign(payload, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

        Assert.Equal("evt_test_1", result.Reference);
        Assert.Equal("customer.created", result.Type);
        Assert.Equal(payload, result.Payload);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), result.OccurredAt);
    }

    /// <summary>Rejects tampered payloads and stale delivery signatures.</summary>
    [Fact]
    public void Verify_RejectsTamperedOrStaleSignatures()
    {
        var payload = Payload(false);
        var verifier = new StripeWebhookVerifier(Secret, false);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        Assert.Throws<StripeException>(() => verifier.Verify(payload + " ", Sign(payload, timestamp)));
        Assert.Throws<StripeException>(() => verifier.Verify(payload, Sign(payload, timestamp - 600)));
    }

    /// <summary>Rejects events from a different Stripe environment.</summary>
    [Fact]
    public void Verify_RejectsWrongMode()
    {
        var payload = Payload(true);
        var verifier = new StripeWebhookVerifier(Secret, false);

        Assert.Throws<InvalidOperationException>(() => verifier.Verify(payload, Sign(payload, DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
    }

    /// <summary>Rejects requests with missing signatures before parsing.</summary>
    [Fact]
    public void Verify_RejectsMissingSignature()
    {
        var verifier = new StripeWebhookVerifier(Secret, false);

        Assert.Throws<ArgumentException>(() => verifier.Verify(Payload(false), ""));
    }

    private static string Payload(bool liveMode) => JsonSerializer.Serialize(new
    {
        id = "evt_test_1",
        @object = "event",
        api_version = StripeConfiguration.ApiVersion,
        created = 1700000000,
        livemode = liveMode,
        type = "customer.created",
        data = new { @object = new { id = "cus_test_1", @object = "customer" } }
    });

    private static string Sign(string payload, long timestamp)
    {
        var bytes = Encoding.UTF8.GetBytes($"{timestamp}.{payload}");
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), bytes);
        return $"t={timestamp},v1={Convert.ToHexString(signature).ToLowerInvariant()}";
    }
}
