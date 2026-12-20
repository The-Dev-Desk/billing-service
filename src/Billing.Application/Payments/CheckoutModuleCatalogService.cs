using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads configured module codes only after checking current payer authority.</summary>
public sealed class CheckoutModuleCatalogService
{
    private readonly BillingAccountService accounts;
    private readonly CheckoutCatalog catalog;

    /// <summary>Creates an authorized module catalog reader.</summary>
    /// <param name="accounts">The current payer authority service.</param>
    /// <param name="catalog">The server-owned catalog snapshot.</param>
    public CheckoutModuleCatalogService(BillingAccountService accounts, CheckoutCatalog catalog)
    {
        this.accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>Reads one configured module-code page for an authorized payer owner.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="startingAfter">The previous module-code cursor, or null for the first page.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The page; it does not establish price, availability, purchase, or entitlement.</returns>
    public async Task<CheckoutModulePage> ListAsync(Guid accountId, string? startingAfter, string accessToken, CancellationToken cancellationToken)
    {
        if (!CheckoutCatalog.IsValidModuleCursor(startingAfter))
            throw new ArgumentException("The module cursor is invalid.", nameof(startingAfter));
        await accounts.GetAuthorizedAsync(accountId, accessToken, cancellationToken);
        return catalog.ListModules(startingAfter);
    }
}
