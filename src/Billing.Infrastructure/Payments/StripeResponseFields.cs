using System.Text.Json;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Reads required Stripe response fields without relying on SDK default values.</summary>
internal static class StripeResponseFields
{
    /// <summary>Reads a required boolean field from a Stripe response object.</summary>
    /// <param name="entity">The provider response object.</param>
    /// <param name="name">The JSON field name.</param>
    /// <returns>The provider's boolean value.</returns>
    /// <exception cref="InvalidOperationException">The field is absent or not a boolean.</exception>
    internal static bool RequiredBoolean(StripeEntity entity, string name)
    {
        if (entity.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw)
            throw new InvalidOperationException("Stripe returned a response without readable source data.");
        return RequiredBoolean(raw, name);
    }

    /// <summary>Reads a boolean from the raw response of a Stripe list operation.</summary>
    /// <param name="entity">The provider list response.</param>
    /// <param name="name">The JSON field name.</param>
    /// <returns>The provider's boolean value.</returns>
    internal static bool RequiredResponseBoolean(StripeEntity entity, string name)
    {
        var content = entity.StripeResponse?.Content;
        if (string.IsNullOrEmpty(content))
            throw new InvalidOperationException("Stripe returned a list without readable source data.");
        using var document = JsonDocument.Parse(content);
        return RequiredBoolean(document.RootElement, name);
    }

    /// <summary>Reads a boolean from a nested JSON object on a Stripe entity.</summary>
    /// <param name="entity">The provider response object.</param>
    /// <param name="objectName">The nested JSON object name.</param>
    /// <param name="name">The nested boolean field name.</param>
    /// <returns>The provider's boolean value.</returns>
    internal static bool RequiredNestedBoolean(StripeEntity entity, string objectName, string name)
    {
        if (entity.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw || !raw.TryGetProperty(objectName, out var nested))
            throw new InvalidOperationException("Stripe returned a response without required nested data.");
        return RequiredBoolean(nested, name);
    }

    /// <summary>Reads a required boolean from a JSON response object.</summary>
    /// <param name="raw">The JSON response object.</param>
    /// <param name="name">The field name.</param>
    /// <returns>The provider's boolean value.</returns>
    /// <exception cref="InvalidOperationException">The field is absent or not a boolean.</exception>
    internal static bool RequiredBoolean(JsonElement raw, string name)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty(name, out var value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException("Stripe returned a response without a required boolean field.");
        return value.GetBoolean();
    }

    /// <summary>Reads a required nonnegative integer from a JSON response object.</summary>
    /// <param name="raw">The JSON response object.</param>
    /// <param name="name">The field name.</param>
    /// <returns>The provider's integer value.</returns>
    /// <exception cref="InvalidOperationException">The field is absent, invalid, or negative.</exception>
    internal static long RequiredNonnegativeInteger(JsonElement raw, string name)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt64(out var value) || value < 0)
            throw new InvalidOperationException("Stripe returned a response with an invalid amount or timestamp.");
        return value;
    }

    /// <summary>Reads a required nonnegative Unix timestamp from a JSON response object.</summary>
    /// <param name="raw">The JSON response object.</param>
    /// <param name="name">The field name.</param>
    /// <returns>The timestamp in UTC.</returns>
    /// <exception cref="InvalidOperationException">The timestamp is absent or out of range.</exception>
    internal static DateTimeOffset RequiredTimestamp(JsonElement raw, string name)
    {
        var seconds = RequiredNonnegativeInteger(raw, name);
        if (seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            throw new InvalidOperationException("Stripe returned a response with an invalid timestamp.");
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }
}
