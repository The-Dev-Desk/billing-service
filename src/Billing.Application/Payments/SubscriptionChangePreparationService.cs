using System.Collections.ObjectModel;
using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Authorizes and plans a proposed subscription change without mutating Stripe.</summary>
/// <remarks>Checks are point-in-time and do not reserve provider state, authorize a later retry, or establish payment or entitlement.</remarks>
internal sealed class SubscriptionChangePreparationService
{
    private readonly BillingCustomerAccess customers;
    private readonly CheckoutProposalService proposals;
    private readonly ICheckoutComparisonReader comparisons;
    private readonly ISubscriptionReader subscriptions;
    private readonly ICheckoutPriceValidator prices;
    private readonly CheckoutCatalog catalog;

    /// <summary>Creates a subscription change preparation service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="proposals">The organization authority verifier.</param>
    /// <param name="comparisons">The recorded Checkout comparison reader.</param>
    /// <param name="subscriptions">The current subscription item reader.</param>
    /// <param name="prices">The configured price validator.</param>
    /// <param name="catalog">The server-owned module catalog.</param>
    internal SubscriptionChangePreparationService(BillingCustomerAccess customers, CheckoutProposalService proposals,
        ICheckoutComparisonReader comparisons, ISubscriptionReader subscriptions, ICheckoutPriceValidator prices, CheckoutCatalog catalog)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.comparisons = comparisons ?? throw new ArgumentNullException(nameof(comparisons));
        this.subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        this.prices = prices ?? throw new ArgumentNullException(nameof(prices));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>Checks current payer and organization authority and resolves the desired prices.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="purchases">The complete desired organization purchases.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The authorized proposal, or null when the recorded completion is unavailable.</returns>
    internal async Task<AuthorizedSubscriptionChange?> AuthorizeAsync(Guid accountId, string sessionReference, IEnumerable<ModulePurchase> purchases,
        string accessToken, CancellationToken cancellationToken)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(sessionReference));
        var draft = new CheckoutDraft(accountId, purchases);
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var basis = await comparisons.FindAsync(accountId, customer, sessionReference, cancellationToken);
        if (basis is null)
            return null;
        await proposals.EnsureAuthorizedAsync(accountId, basis.Completion.Proposal, accessToken, cancellationToken);
        await proposals.EnsureAuthorizedAsync(accountId, basis.Completion.Proposal with { Items = draft.Items }, accessToken, cancellationToken);
        var allocations = Array.AsReadOnly(draft.Items.Select(item =>
            new ResolvedSubscriptionChangeAllocation(item, catalog.ResolvePrice(item.ModuleCode))).ToArray());
        var desired = allocations.GroupBy(item => item.PriceReference, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Purchase.Seats), StringComparer.Ordinal);
        return new AuthorizedSubscriptionChange(accountId, sessionReference, customer, basis, allocations,
            new ReadOnlyDictionary<string, long>(desired));
    }

    /// <summary>Checks the provider basis and produces deterministic item modifications.</summary>
    /// <param name="authorized">The point-in-time authorized proposal.</param>
    /// <param name="cancellationToken">The caller's bounded provider token.</param>
    /// <returns>The checked provider basis and proposed changes.</returns>
    internal async Task<PreparedSubscriptionChange> PrepareAsync(AuthorizedSubscriptionChange authorized, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        var page = await subscriptions.ListItemsAsync(authorized.CustomerReference, authorized.Basis.Completion.SubscriptionReference, null, cancellationToken);
        if (page.HasPendingUpdate != false || page.PendingUpdateExpiresAt is not null ||
            CheckoutQuantityComparisonService.Compare(authorized.Basis.OriginalLines, page).Matches != true ||
            page.Items.Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).Count() != page.Items.Count)
            throw new SubscriptionChangePreviewUnavailableException();
        var changes = SubscriptionChangeItemPlanner.Plan(page.Items, authorized.Desired);
        if (changes.Count is 0 or > 20)
            throw new SubscriptionChangePreviewUnavailableException();
        await prices.ValidateAsync(authorized.Desired.Keys.ToArray(), cancellationToken);
        return new PreparedSubscriptionChange(authorized, page, changes);
    }
}

/// <summary>Captures the authorized proposed allocation and original Checkout basis.</summary>
/// <param name="AccountId">The paying account.</param>
/// <param name="SessionReference">The recorded Checkout session.</param>
/// <param name="CustomerReference">The journaled provider customer.</param>
/// <param name="Basis">The recorded original Checkout basis.</param>
/// <param name="Allocations">The complete proposed purchases with their resolved provider prices.</param>
/// <param name="Desired">The proposed provider quantities by price.</param>
internal sealed record AuthorizedSubscriptionChange(Guid AccountId, string SessionReference, string CustomerReference,
    CheckoutComparisonBasis Basis, IReadOnlyList<ResolvedSubscriptionChangeAllocation> Allocations, IReadOnlyDictionary<string, long> Desired);

/// <summary>Pairs an organization purchase with its server-resolved provider price.</summary>
/// <param name="Purchase">The proposed organization purchase.</param>
/// <param name="PriceReference">The resolved provider price.</param>
internal sealed record ResolvedSubscriptionChangeAllocation(ModulePurchase Purchase, string PriceReference);

/// <summary>Captures a checked, point-in-time provider basis and its proposed item changes.</summary>
/// <param name="Authorized">The authorized proposed allocation.</param>
/// <param name="Page">The provider subscription item page.</param>
/// <param name="Changes">The ordered provider item modifications.</param>
internal sealed record PreparedSubscriptionChange(AuthorizedSubscriptionChange Authorized, SubscriptionItemPage Page,
    IReadOnlyList<SubscriptionChangeItem> Changes);
