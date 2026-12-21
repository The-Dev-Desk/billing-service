using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Provides shared validation and request helpers for Stripe operations.</summary>
internal static class StripeOperationHelpers
{
    /// <summary>Requires a configured Stripe test-mode secret or restricted key.</summary>
    /// <param name="client">The configured Stripe client.</param>
    internal static void RequireTestClient(IStripeClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var key = client.ApiKey;
        if (string.IsNullOrWhiteSpace(key) || key.Length <= 8 || key.Any(char.IsWhiteSpace) ||
            !(key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal)))
            throw new InvalidOperationException("This Stripe operation requires a test-mode key.");
    }

    /// <summary>Validates the local account and operation identifiers.</summary>
    /// <param name="accountId">The local billing account identifier.</param>
    /// <param name="operationId">The operation identifier.</param>
    internal static void ValidateIdentifiers(Guid accountId, Guid operationId)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        if (operationId == Guid.Empty)
            throw new ArgumentException("An operation identifier is required.", nameof(operationId));
    }

    /// <summary>Requires a nonempty provider reference.</summary>
    /// <param name="value">The provider reference.</param>
    /// <param name="name">The input parameter name.</param>
    internal static void RequireInput(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("A provider reference is required.", name);
    }

    /// <summary>Requires an absolute HTTPS URL without user information.</summary>
    /// <param name="value">The URL to validate.</param>
    /// <param name="name">The input parameter name.</param>
    internal static void ValidateUrl(Uri value, string name)
    {
        if (value is null || !value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(value.UserInfo))
            throw new ArgumentException("An absolute HTTPS URL without user information is required.", name);
    }

    /// <summary>Creates non-sensitive metadata for a provider operation.</summary>
    /// <param name="accountId">The local payer identifier.</param>
    /// <param name="operationId">The provider operation identifier.</param>
    /// <returns>The provider metadata.</returns>
    internal static Dictionary<string, string> OperationMetadata(Guid accountId, Guid operationId) => new()
    {
        ["billing_account_id"] = accountId.ToString("D"),
        ["billing_operation_id"] = operationId.ToString("D")
    };

    /// <summary>Creates the Stripe idempotency options for one provider operation.</summary>
    /// <param name="operation">The operation category.</param>
    /// <param name="accountId">The local payer identifier.</param>
    /// <param name="operationId">The provider operation identifier.</param>
    /// <returns>The provider request options.</returns>
    internal static RequestOptions Request(string operation, Guid accountId, Guid operationId) => new()
    {
        IdempotencyKey = $"billing:{operation}:{accountId:N}:{operationId:N}"
    };

    /// <summary>Requires a provider response identifier.</summary>
    /// <param name="reference">The provider identifier.</param>
    /// <param name="kind">The provider object kind for the error.</param>
    /// <returns>The validated identifier.</returns>
    internal static string RequireReference(string? reference, string kind) =>
        !string.IsNullOrWhiteSpace(reference) ? reference : throw new InvalidOperationException($"Stripe returned a {kind} without an identifier.");

    /// <summary>Validates and maps a provider-hosted session.</summary>
    /// <param name="reference">The provider session identifier.</param>
    /// <param name="url">The provider-hosted URL.</param>
    /// <returns>The validated hosted session.</returns>
    internal static HostedSession Hosted(string? reference, string? url)
    {
        var id = RequireReference(reference, "session");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("Stripe returned a session without a valid HTTPS URL.");
        return new HostedSession(id, uri);
    }
}
