namespace Billing.Application.Payments;

/// <summary>Compares original Checkout quantities with one bounded page of current subscription items.</summary>
/// <remarks>The result is informational and does not establish payment, current organization allocations, or entitlements.</remarks>
public sealed class CheckoutQuantityComparisonService
{
    private readonly BillingCustomerAccess customers;
    private readonly CheckoutProposalService proposals;
    private readonly ICheckoutComparisonReader comparisons;
    private readonly ISubscriptionReader subscriptions;
    private readonly TimeProvider clock;

    /// <summary>Creates a Checkout quantity comparison service.</summary>
    /// <param name="customers">The authorized journaled customer resolver.</param>
    /// <param name="proposals">The current proposal authority verifier.</param>
    /// <param name="comparisons">The original Checkout comparison basis reader.</param>
    /// <param name="subscriptions">The current provider subscription reader.</param>
    /// <param name="clock">The comparison clock.</param>
    public CheckoutQuantityComparisonService(BillingCustomerAccess customers, CheckoutProposalService proposals,
        ICheckoutComparisonReader comparisons, ISubscriptionReader subscriptions, TimeProvider clock)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.comparisons = comparisons ?? throw new ArgumentNullException(nameof(comparisons));
        this.subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Compares provider quantities after checking current payer and proposal organization authority.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The test-mode Checkout session identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The comparison, or null if the completion has not been recorded.</returns>
    public async Task<CheckoutQuantityComparison?> CompareAsync(Guid accountId, string sessionReference, string accessToken,
        CancellationToken cancellationToken)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(sessionReference));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var basis = await comparisons.FindAsync(accountId, customer, sessionReference, cancellationToken);
        if (basis is null)
            return null;
        await proposals.EnsureAuthorizedAsync(accountId, basis.Completion.Proposal, accessToken, cancellationToken);
        var page = await subscriptions.ListItemsAsync(customer, basis.Completion.SubscriptionReference, null, cancellationToken);
        var (matches, reason) = Compare(basis.OriginalLines, page);
        return new CheckoutQuantityComparison(sessionReference, basis.Completion.SubscriptionReference, matches, reason, clock.GetUtcNow());
    }

    /// <summary>Compares validated original price totals with a bounded current provider page.</summary>
    /// <param name="original">The original aggregated provider price quantities.</param>
    /// <param name="page">The provider subscription item page.</param>
    /// <returns>The comparison result and an incomplete reason when applicable.</returns>
    internal static (bool? Matches, string? Reason) Compare(IReadOnlyList<CheckoutLine> original, SubscriptionItemPage page)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(page);
        if (page.Items is null || page.Items.Count > 25 || page.Items.Any(item => item is null || item.Reference is null ||
            !SubscriptionQueryService.IsValidItemCursor(item.Reference) || item.PriceReference is null ||
            !ProviderCursor.IsValid(item.PriceReference, "price_") || item.Quantity < 0) ||
            page.Items.Select(item => item.Reference).Distinct(StringComparer.Ordinal).Count() != page.Items.Count)
            throw new InvalidDataException("The subscription item page is invalid.");
        if (page.NextCursor is not null)
            return (null, "more-items");
        if (page.Items.Any(item => item.Quantity is null))
            return (null, "quantity-unavailable");
        var actual = page.Items.GroupBy(item => item.PriceReference, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity!.Value), StringComparer.Ordinal);
        var expected = original.ToDictionary(item => item.PriceReference, item => item.Quantity, StringComparer.Ordinal);
        var matches = actual.Count == expected.Count && expected.All(item => actual.TryGetValue(item.Key, out var quantity) && quantity == item.Value);
        return (matches, null);
    }
}
