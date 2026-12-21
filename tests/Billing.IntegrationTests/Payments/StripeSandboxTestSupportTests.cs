using System.Text.Json;
using Xunit;

namespace Billing.IntegrationTests.Payments;

/// <summary>Verifies sanitized sandbox test diagnostics without contacting Stripe.</summary>
public sealed class StripeSandboxTestSupportTests
{
    /// <summary>Reports a fixed failure category without the original exception details.</summary>
    /// <param name="kind">The simulated failure type.</param>
    /// <param name="category">The expected non-sensitive category.</param>
    [Theory]
    [InlineData("network", "network-error")]
    [InlineData("json", "invalid-json")]
    [InlineData("cancel", "timeout-or-cancellation")]
    [InlineData("state", "invalid-provider-state")]
    public async Task ProviderAsync_SanitizesFailure(string kind, string category)
    {
        Exception failure = kind switch
        {
            "network" => new HttpRequestException("sensitive provider detail"),
            "json" => new JsonException("sensitive provider detail"),
            "cancel" => new OperationCanceledException("sensitive provider detail"),
            _ => new InvalidOperationException("sensitive provider detail")
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StripeSandboxTestSupport.ProviderAsync<int>(
            () => Task.FromException<int>(failure), "test stage"));

        Assert.Equal($"Stripe sandbox test failed during test stage ({category}); inspect the sandbox without exposing provider responses.", exception.Message);
        Assert.Null(exception.InnerException);
    }
}
