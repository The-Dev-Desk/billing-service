using System.Text.Json;
using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Authorizes and coordinates hosted subscription Checkout sessions for a payer.</summary>
/// <remarks>A hosted session is not proof of payment or an entitlement.</remarks>
public sealed class CheckoutService
{
    private readonly IBillingAccountStore accounts;
    private readonly IOrganizationBillingAuthorizer authorizer;
    private readonly BillingAccountService accountService;
    private readonly IExternalOperationJournal journal;
    private readonly IPaymentGateway gateway;
    private readonly CheckoutCatalog catalog;
    private readonly ICheckoutPriceValidator priceValidator;
    private readonly ICheckoutReplacementJournal replacements;
    private readonly ICheckoutReplacementValidator replacementValidator;

    /// <summary>Creates a checkout coordinator.</summary>
    /// <param name="accounts">The payer association store.</param>
    /// <param name="authorizer">The current organization-authority verifier.</param>
    /// <param name="accountService">The payer authorization service.</param>
    /// <param name="journal">The durable provider operation journal.</param>
    /// <param name="gateway">The payment provider adapter.</param>
    /// <param name="catalog">The trusted server-side catalog.</param>
    /// <param name="priceValidator">The provider price compatibility validator.</param>
    /// <param name="replacements">The journal for replacing expired sessions.</param>
    /// <param name="replacementValidator">The provider replacement safety validator.</param>
    public CheckoutService(IBillingAccountStore accounts, IOrganizationBillingAuthorizer authorizer, BillingAccountService accountService,
        IExternalOperationJournal journal, IPaymentGateway gateway, CheckoutCatalog catalog, ICheckoutPriceValidator priceValidator,
        ICheckoutReplacementJournal replacements, ICheckoutReplacementValidator replacementValidator)
    {
        this.accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        this.authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
        this.accountService = accountService ?? throw new ArgumentNullException(nameof(accountService));
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.priceValidator = priceValidator ?? throw new ArgumentNullException(nameof(priceValidator));
        this.replacements = replacements ?? throw new ArgumentNullException(nameof(replacements));
        this.replacementValidator = replacementValidator ?? throw new ArgumentNullException(nameof(replacementValidator));
    }

    /// <summary>Creates or replays the payer's initial hosted checkout session.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="operationId">The stable checkout attempt identifier.</param>
    /// <param name="purchases">The proposed organization-module seat purchases.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hosted session; its creation does not imply payment.</returns>
    /// <exception cref="BillingAccountAccessException">The account or an organization is inaccessible.</exception>
    /// <exception cref="PaymentOperationException">The operation is busy, conflicts, or requires reconciliation.</exception>
    public async Task<HostedSession> StartAsync(Guid accountId, Guid operationId, IEnumerable<ModulePurchase> purchases,
        string accessToken, CancellationToken cancellationToken) =>
        await StartCoreAsync(accountId, operationId, purchases, accessToken, null, false, cancellationToken);

    /// <summary>Replaces a recorded expired Checkout session, or replays the same replacement attempt.</summary>
    /// <remarks>A replacement does not establish payment or entitlements.</remarks>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="operationId">The new stable operation identifier.</param>
    /// <param name="purchases">The proposed organization-module seat purchases.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="previousReference">The expected previously recorded session identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hosted replacement session.</returns>
    public async Task<HostedSession> ReplaceAsync(Guid accountId, Guid operationId, IEnumerable<ModulePurchase> purchases,
        string accessToken, string previousReference, CancellationToken cancellationToken)
    {
        if (previousReference is null || !ProviderCursor.IsValid(previousReference, "cs_test_"))
            throw new ArgumentException("A valid previous Checkout session is required.", nameof(previousReference));
        return await StartCoreAsync(accountId, operationId, purchases, accessToken, previousReference, false, cancellationToken);
    }

    internal Task<HostedSession> ResumeAsync(Guid accountId, Guid operationId, IEnumerable<ModulePurchase> purchases,
        string accessToken, string? previousReference, CancellationToken cancellationToken) =>
        StartCoreAsync(accountId, operationId, purchases, accessToken, previousReference, true, cancellationToken);

    private async Task<HostedSession> StartCoreAsync(Guid accountId, Guid operationId, IEnumerable<ModulePurchase> purchases,
        string accessToken, string? previousReference, bool existingOnly, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty)
            throw new ArgumentException("A checkout operation identifier is required.", nameof(operationId));
        var draft = new CheckoutDraft(accountId, purchases);
        var account = await accountService.GetAuthorizedAsync(accountId, accessToken, cancellationToken);

        foreach (var organizationId in draft.Items.Select(item => item.OrganizationId).Distinct())
        {
            if (!await accounts.IsLinkedAsync(accountId, organizationId, cancellationToken) ||
                (organizationId != account.AuthorityOrganizationId &&
                 !await authorizer.IsOwnerWithTenantAccessAsync(organizationId, accessToken, cancellationToken)))
                throw new BillingAccountAccessException();
        }

        var resolved = draft.Items.OrderBy(item => item.OrganizationId).ThenBy(item => item.ModuleCode, StringComparer.Ordinal)
            .Select(item => new ResolvedPurchase(item.OrganizationId, item.ModuleCode, item.Seats, catalog.ResolvePrice(item.ModuleCode)))
            .ToArray();
        var canonical = previousReference is null ? JsonSerializer.Serialize(new
        {
            version = 2,
            items = resolved,
            successUrl = catalog.SuccessUrl.OriginalString,
            cancelUrl = catalog.CancelUrl.OriginalString
        }) : JsonSerializer.Serialize(new
        {
            version = 3,
            previousSession = previousReference,
            items = resolved,
            successUrl = catalog.SuccessUrl.OriginalString,
            cancelUrl = catalog.CancelUrl.OriginalString
        });

        string customer;
        if (previousReference is null && !existingOnly)
        {
            var customerClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", cancellationToken);
            customer = customerClaim.Status switch
            {
                ExternalOperationClaimStatus.Completed => RequiredReference(customerClaim),
                ExternalOperationClaimStatus.Acquired => await CreateCustomerAsync(accountId, customerClaim, cancellationToken),
                _ => throw new PaymentOperationException(customerClaim.Status)
            };
        }
        else
        {
            customer = await journal.FindCompletedCustomerAsync(accountId, cancellationToken) ?? throw new CustomerNotReadyException();
            if (previousReference is not null)
                await replacementValidator.EnsureReplaceableAsync(previousReference, customer, cancellationToken);
        }

        var checkoutClaim = existingOnly
            ? await journal.ClaimExistingCheckoutAsync(accountId, operationId, canonical, cancellationToken)
            : previousReference is null
            ? await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operationId, canonical, cancellationToken)
            : await replacements.ClaimReplacementAsync(accountId, previousReference, operationId, canonical, cancellationToken);
        if (checkoutClaim.Status == ExternalOperationClaimStatus.Completed)
        {
            var reference = RequiredReference(checkoutClaim);
            if (!Uri.TryCreate(checkoutClaim.ResultUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo))
                throw new InvalidOperationException("The recorded checkout result has an invalid URL.");
            return new HostedSession(reference, url);
        }
        if (checkoutClaim.Status != ExternalOperationClaimStatus.Acquired)
            throw new PaymentOperationException(checkoutClaim.Status);

        try
        {
            await priceValidator.ValidateAsync(resolved.Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).ToArray(), cancellationToken);
        }
        catch (CheckoutPriceConfigurationException)
        {
            if (!await journal.ReleaseCheckoutBeforeProviderCallAsync(accountId, operationId, RequiredLease(checkoutClaim), cancellationToken))
                throw new PaymentOperationException(ExternalOperationClaimStatus.Busy);
            throw;
        }
        var request = new CheckoutRequest(accountId, operationId, customer,
            resolved.GroupBy(item => item.PriceReference, StringComparer.Ordinal)
                .Select(group => new CheckoutLine(group.Key, group.Sum(item => (long)item.Seats))).ToArray(),
            catalog.SuccessUrl, catalog.CancelUrl);
        var session = await gateway.CreateCheckoutAsync(request, cancellationToken);
        if (!await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operationId, RequiredLease(checkoutClaim),
            session.Reference, session.Url.OriginalString, cancellationToken))
            throw new PaymentOperationException(ExternalOperationClaimStatus.Busy);
        return session;
    }

    private async Task<string> CreateCustomerAsync(Guid accountId, ExternalOperationClaim claim, CancellationToken cancellationToken)
    {
        var customer = await gateway.CreateCustomerAsync(accountId, accountId, cancellationToken);
        if (!await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, RequiredLease(claim), customer, null, cancellationToken))
            throw new PaymentOperationException(ExternalOperationClaimStatus.Busy);
        return customer;
    }

    private static Guid RequiredLease(ExternalOperationClaim claim) => claim.LeaseId is { } lease && lease != Guid.Empty
        ? lease : throw new InvalidOperationException("An acquired provider operation has no lease.");

    private static string RequiredReference(ExternalOperationClaim claim) => !string.IsNullOrWhiteSpace(claim.ResultReference)
        ? claim.ResultReference : throw new InvalidOperationException("A completed provider operation has no reference.");

    private sealed record ResolvedPurchase(Guid OrganizationId, string ModuleCode, int Seats, string PriceReference);
}
