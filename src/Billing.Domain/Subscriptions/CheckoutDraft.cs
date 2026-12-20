using System.Collections.ObjectModel;

namespace Billing.Domain.Subscriptions;

/// <summary>Groups proposed module purchases for one billing account.</summary>
/// <remarks>A draft is not evidence of payment or an entitlement to a module.</remarks>
public sealed class CheckoutDraft
{
    /// <summary>The maximum number of recurring items supported by a checkout session.</summary>
    public const int MaximumItems = 20;

    private readonly ReadOnlyCollection<ModulePurchase> items;

    /// <summary>Creates a validated checkout draft.</summary>
    /// <param name="billingAccountId">The account that would pay for the purchases.</param>
    /// <param name="items">The proposed organization and module purchases.</param>
    /// <exception cref="ArgumentException">An identifier or purchase list is invalid.</exception>
    /// <exception cref="ArgumentNullException">The purchase list is null.</exception>
    public CheckoutDraft(Guid billingAccountId, IEnumerable<ModulePurchase> items)
    {
        if (billingAccountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(billingAccountId));
        ArgumentNullException.ThrowIfNull(items);

        var purchases = items.Take(MaximumItems + 1).ToArray();
        if (purchases.Length == 0 || purchases.Length > MaximumItems || purchases.Any(item => item is null))
            throw new ArgumentException($"A draft must contain between 1 and {MaximumItems} purchases.", nameof(items));
        if (purchases.Select(item => (item.OrganizationId, item.ModuleCode)).Distinct().Count() != purchases.Length)
            throw new ArgumentException("An organization and module can appear only once in a draft.", nameof(items));

        BillingAccountId = billingAccountId;
        this.items = Array.AsReadOnly(purchases);
    }

    /// <summary>Gets the account that would pay for the purchases.</summary>
    public Guid BillingAccountId { get; }

    /// <summary>Gets the proposed purchases.</summary>
    public IReadOnlyList<ModulePurchase> Items => items;
}
