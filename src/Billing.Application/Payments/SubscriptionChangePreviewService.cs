using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Previews proposed organization-module quantities without mutating Stripe or granting access.</summary>
public sealed class SubscriptionChangePreviewService
{
    private readonly BillingCustomerAccess customers;
    private readonly CheckoutProposalService proposals;
    private readonly ICheckoutComparisonReader comparisons;
    private readonly ISubscriptionReader subscriptions;
    private readonly ICheckoutPriceValidator prices;
    private readonly CheckoutCatalog catalog;
    private readonly ISubscriptionChangePreviewSource provider;

    /// <summary>Creates a subscription change preview coordinator.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="proposals">The organization authority verifier.</param>
    /// <param name="comparisons">The recorded Checkout comparison reader.</param>
    /// <param name="subscriptions">The current subscription item reader.</param>
    /// <param name="prices">The configured price validator.</param>
    /// <param name="catalog">The server-owned module catalog.</param>
    /// <param name="provider">The provider invoice preview source.</param>
    public SubscriptionChangePreviewService(BillingCustomerAccess customers, CheckoutProposalService proposals,
        ICheckoutComparisonReader comparisons, ISubscriptionReader subscriptions, ICheckoutPriceValidator prices,
        CheckoutCatalog catalog, ISubscriptionChangePreviewSource provider)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.comparisons = comparisons ?? throw new ArgumentNullException(nameof(comparisons));
        this.subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        this.prices = prices ?? throw new ArgumentNullException(nameof(prices));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>Previews a full replacement proposal for a recorded Checkout subscription.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded test-mode Checkout session.</param>
    /// <param name="purchases">The complete proposed organization-module purchases.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A non-binding provider estimate, or null if the completion is not recorded.</returns>
    public async Task<SubscriptionChangePreview?> PreviewAsync(Guid accountId, string sessionReference, IEnumerable<ModulePurchase> purchases,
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
        var desired = draft.Items.GroupBy(item => catalog.ResolvePrice(item.ModuleCode), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Seats), StringComparer.Ordinal);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var page = await subscriptions.ListItemsAsync(customer, basis.Completion.SubscriptionReference, null, timeout.Token);
        if (page.HasPendingUpdate != false || page.PendingUpdateExpiresAt is not null ||
            CheckoutQuantityComparisonService.Compare(basis.OriginalLines, page).Matches != true ||
            page.Items.Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).Count() != page.Items.Count)
            throw new SubscriptionChangePreviewUnavailableException();
        var changes = SubscriptionChangeItemPlanner.Plan(page.Items, desired);
        if (changes.Count is 0 or > 20)
            throw new SubscriptionChangePreviewUnavailableException();
        await prices.ValidateAsync(desired.Keys.ToArray(), timeout.Token);
        return await provider.PreviewAsync(customer, basis.Completion.SubscriptionReference, changes, timeout.Token);
    }
}
