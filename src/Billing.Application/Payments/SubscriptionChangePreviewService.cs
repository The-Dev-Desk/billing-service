using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Previews proposed organization-module quantities without mutating Stripe or granting access.</summary>
public sealed class SubscriptionChangePreviewService
{
    private readonly SubscriptionChangePreparationService preparation;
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
        preparation = new SubscriptionChangePreparationService(customers, proposals, comparisons, subscriptions, prices, catalog);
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
        var authorized = await preparation.AuthorizeAsync(accountId, sessionReference, purchases, accessToken, cancellationToken);
        if (authorized is null)
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var plan = await preparation.PrepareAsync(authorized, timeout.Token);
        return await provider.PreviewAsync(authorized.CustomerReference, authorized.Basis.Completion.SubscriptionReference, plan.Changes, timeout.Token);
    }
}
