namespace Billing.Application.Payments;

/// <summary>Contains one page of configured module codes, not provider prices or entitlements.</summary>
/// <param name="ModuleCodes">The configured application module identifiers.</param>
/// <param name="NextCursor">The cursor for another page, or null at the end.</param>
public sealed record CheckoutModulePage(IReadOnlyList<string> ModuleCodes, string? NextCursor);
