using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads provider payment intents after checking current payer authority.</summary>
public sealed class PaymentIntentQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly IPaymentIntentReader paymentIntents;

    /// <summary>Creates a payment intent query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="paymentIntents">The provider payment intent reader.</param>
    public PaymentIntentQueryService(BillingCustomerAccess customers, IPaymentIntentReader paymentIntents)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.paymentIntents = paymentIntents ?? throw new ArgumentNullException(nameof(paymentIntents));
    }

    /// <summary>Validates an optional payment intent pagination cursor.</summary>
    /// <param name="cursor">The provider payment intent identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "pi_");

    /// <summary>Reads a page of current payment intents for an authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cursor">The provider payment intent cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider payment intent page.</returns>
    /// <exception cref="ArgumentException">The cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<PaymentIntentPage> ListAsync(Guid accountId, string accessToken, string? cursor, CancellationToken cancellationToken)
    {
        if (!IsValidCursor(cursor))
            throw new ArgumentException("The payment intent cursor is invalid.", nameof(cursor));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await paymentIntents.ListAsync(customer, cursor, cancellationToken);
    }
}
