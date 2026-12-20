using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads provider subscription state after checking current payer authority.</summary>
/// <remarks>Subscription state is not a payment, seat allocation, or entitlement decision.</remarks>
public sealed class SubscriptionQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly ISubscriptionReader subscriptions;

    /// <summary>Creates a subscription query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="subscriptions">The provider subscription reader.</param>
    public SubscriptionQueryService(BillingCustomerAccess customers, ISubscriptionReader subscriptions)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
    }

    /// <summary>Validates an optional subscription pagination cursor.</summary>
    /// <param name="cursor">The provider subscription identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "sub_");

    /// <summary>Validates an optional subscription-item pagination cursor.</summary>
    /// <param name="cursor">The provider item identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidItemCursor(string? cursor) => ProviderCursor.IsValid(cursor, "si_");

    /// <summary>Reads a page of current provider subscriptions for an authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cursor">The provider subscription cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider subscription page.</returns>
    /// <exception cref="ArgumentException">The cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<SubscriptionPage> ListAsync(Guid accountId, string accessToken, string? cursor, CancellationToken cancellationToken)
    {
        if (!IsValidCursor(cursor))
            throw new ArgumentException("The subscription cursor is invalid.", nameof(cursor));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await subscriptions.ListAsync(customer, cursor, cancellationToken);
    }

    /// <summary>Reads a page of items from a subscription belonging to the authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="subscriptionReference">The provider subscription identifier.</param>
    /// <param name="cursor">The provider item cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider subscription-item page.</returns>
    /// <exception cref="ArgumentException">The subscription identifier or cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    /// <exception cref="SubscriptionAccessException">The subscription is inaccessible.</exception>
    public async Task<SubscriptionItemPage> ListItemsAsync(Guid accountId, string accessToken, string subscriptionReference, string? cursor,
        CancellationToken cancellationToken)
    {
        if (subscriptionReference is null || !IsValidCursor(subscriptionReference) || !IsValidItemCursor(cursor))
            throw new ArgumentException("The subscription identifier or item cursor is invalid.");
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await subscriptions.ListItemsAsync(customer, subscriptionReference, cursor, cancellationToken);
    }
}
