namespace Billing.Application.Payments;

/// <summary>Previews a proposed subscription change without mutating provider state.</summary>
public interface ISubscriptionChangePreviewSource
{
    /// <summary>Requests a provider invoice preview for a previously authorized customer and subscription.</summary>
    /// <param name="customerReference">The authorized provider customer.</param>
    /// <param name="subscriptionReference">The authorized provider subscription.</param>
    /// <param name="items">The proposed provider item modifications.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A non-binding provider invoice estimate.</returns>
    Task<SubscriptionChangePreview> PreviewAsync(string customerReference, string subscriptionReference,
        IReadOnlyList<SubscriptionChangeItem> items, CancellationToken cancellationToken);
}
