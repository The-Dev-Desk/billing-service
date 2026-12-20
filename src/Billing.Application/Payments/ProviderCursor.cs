namespace Billing.Application.Payments;

/// <summary>Validates provider object identifiers used as pagination cursors.</summary>
public static class ProviderCursor
{
    /// <summary>Checks an optional cursor against the expected provider prefix.</summary>
    /// <param name="cursor">The provider object identifier, or null for the first page.</param>
    /// <param name="prefix">The expected nonempty object prefix.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValid(string? cursor, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return cursor is null || (cursor.Length > prefix.Length && cursor.Length <= 255 &&
            cursor.StartsWith(prefix, StringComparison.Ordinal) &&
            cursor.Skip(prefix.Length).All(character => char.IsAsciiLetterOrDigit(character) || character == '_'));
    }
}
