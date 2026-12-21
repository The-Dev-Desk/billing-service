using System.Text.Json;
using Stripe;

namespace Billing.IntegrationTests.Payments;

/// <summary>Provides configuration access and sanitized errors for opt-in Stripe sandbox tests.</summary>
internal static class StripeSandboxTestSupport
{
    /// <summary>Reads a required process-level sandbox setting without including its value in errors.</summary>
    /// <param name="name">The environment variable name.</param>
    /// <returns>The configured value.</returns>
    internal static string RequiredSetting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value && value == value.Trim()
        ? value : throw new InvalidOperationException($"The required sandbox setting {name} is missing or invalid.");

    /// <summary>Runs a provider operation without exposing provider response details on failure.</summary>
    /// <typeparam name="T">The response type.</typeparam>
    /// <param name="operation">The sandbox operation.</param>
    /// <param name="stage">The non-sensitive operation description.</param>
    /// <returns>The provider response.</returns>
    internal static async Task<T> ProviderAsync<T>(Func<Task<T>> operation, string stage)
    {
        try
        {
            return await operation();
        }
        catch (Exception exception) when (exception is StripeException or HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            throw new InvalidOperationException($"Stripe sandbox test failed during {stage}; inspect the sandbox without exposing provider responses.");
        }
    }
}
