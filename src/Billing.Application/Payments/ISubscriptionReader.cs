namespace Billing.Application.Payments;

/// <summary>Reads provider subscription state for an already-authorized customer.</summary>
public interface ISubscriptionReader
{
    /// <summary>Reads a bounded page of subscriptions for a customer.</summary>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="startingAfter">The provider cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Current provider state, not payment or entitlement confirmation.</returns>
    Task<SubscriptionPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken);

    /// <summary>Reads a page of items only after checking that the subscription belongs to the customer.</summary>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="subscriptionReference">The provider subscription identifier.</param>
    /// <param name="startingAfter">The provider item cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Provider items, not organization allocations or entitlements.</returns>
    /// <exception cref="SubscriptionAccessException">The subscription is inaccessible.</exception>
    Task<SubscriptionItemPage> ListItemsAsync(string customerReference, string subscriptionReference, string? startingAfter,
        CancellationToken cancellationToken);
}
