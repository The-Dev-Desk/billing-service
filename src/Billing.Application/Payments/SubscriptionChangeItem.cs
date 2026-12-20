namespace Billing.Application.Payments;

/// <summary>Describes one proposed provider subscription item modification.</summary>
/// <param name="ItemReference">The existing item identifier, or null when adding a price.</param>
/// <param name="PriceReference">The new price identifier when adding an item, otherwise null.</param>
/// <param name="Quantity">The proposed quantity, or null when deleting an item.</param>
/// <param name="Deleted">Whether the existing item would be removed.</param>
public sealed record SubscriptionChangeItem(string? ItemReference, string? PriceReference, long? Quantity, bool Deleted);
