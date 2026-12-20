using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Validates configured Stripe prices for a proposed Checkout without creating provider resources.</summary>
/// <remarks>Validation does not reserve prices, create a Checkout session, collect payment, or grant access.</remarks>
public sealed class CheckoutValidationService
{
    private readonly CheckoutProposalService proposals;
    private readonly CheckoutCatalog catalog;
    private readonly ICheckoutPriceValidator prices;

    /// <summary>Creates a Checkout validation service.</summary>
    /// <param name="proposals">The current payer and organization authority verifier.</param>
    /// <param name="catalog">The server-owned module catalog.</param>
    /// <param name="prices">The provider price compatibility validator.</param>
    public CheckoutValidationService(CheckoutProposalService proposals, CheckoutCatalog catalog, ICheckoutPriceValidator prices)
    {
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.prices = prices ?? throw new ArgumentNullException(nameof(prices));
    }

    /// <summary>Checks an authorized proposed Checkout's configured recurring prices.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="purchases">The proposed organization-module purchases.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the configured prices pass the current provider checks.</returns>
    public async Task ValidateAsync(Guid accountId, IEnumerable<ModulePurchase> purchases, string accessToken, CancellationToken cancellationToken)
    {
        var draft = new CheckoutDraft(accountId, purchases);
        await proposals.EnsureAuthorizedAsync(accountId, draft.Items, accessToken, cancellationToken);
        var references = draft.Items.Select(item => catalog.ResolvePrice(item.ModuleCode)).Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal).ToArray();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await prices.ValidateAsync(references, timeout.Token);
    }
}
