namespace Billing.Application.Payments;

/// <summary>Derives deterministic provider item modifications from validated unique current prices and desired totals.</summary>
internal static class SubscriptionChangeItemPlanner
{
    /// <summary>Computes ordered modifications; callers must validate the complete current page and desired totals first.</summary>
    /// <param name="current">The validated current subscription items with unique prices.</param>
    /// <param name="desired">The desired positive quantities by provider price.</param>
    /// <returns>The ordered provider modifications.</returns>
    internal static IReadOnlyList<SubscriptionChangeItem> Plan(IReadOnlyList<SubscriptionItemView> current, IReadOnlyDictionary<string, long> desired)
    {
        var changes = new List<SubscriptionChangeItem>();
        foreach (var item in current)
        {
            if (!desired.TryGetValue(item.PriceReference, out var quantity))
                changes.Add(new SubscriptionChangeItem(item.Reference, null, null, true));
            else if (item.Quantity != quantity)
                changes.Add(new SubscriptionChangeItem(item.Reference, null, quantity, false));
        }
        var currentPrices = current.Select(item => item.PriceReference).ToHashSet(StringComparer.Ordinal);
        changes.AddRange(desired.Where(item => !currentPrices.Contains(item.Key))
            .Select(item => new SubscriptionChangeItem(null, item.Key, item.Value, false)));
        return Order(changes);
    }

    /// <summary>Orders validated modifications in the canonical provider request order.</summary>
    /// <param name="items">The provider modifications.</param>
    /// <returns>An immutable ordered snapshot.</returns>
    internal static IReadOnlyList<SubscriptionChangeItem> Order(IEnumerable<SubscriptionChangeItem> items) =>
        Array.AsReadOnly(items.OrderBy(item => item.ItemReference is null ? 1 : 0)
            .ThenBy(item => item.ItemReference ?? item.PriceReference, StringComparer.Ordinal).ToArray());
}
