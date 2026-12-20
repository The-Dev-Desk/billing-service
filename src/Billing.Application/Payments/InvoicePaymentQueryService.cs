using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads provider invoice-payment allocations after checking current payer authority.</summary>
public sealed class InvoicePaymentQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly IInvoicePaymentReader payments;

    /// <summary>Creates an invoice-payment query service.</summary>
    /// <param name="customers">The authorized journaled customer resolver.</param>
    /// <param name="payments">The provider invoice-payment reader.</param>
    public InvoicePaymentQueryService(BillingCustomerAccess customers, IInvoicePaymentReader payments)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.payments = payments ?? throw new ArgumentNullException(nameof(payments));
    }

    /// <summary>Validates an optional provider invoice-payment cursor.</summary>
    /// <param name="cursor">The provider invoice-payment identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "inpay_");

    /// <summary>Reads a page of payments allocated to an invoice belonging to the authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="invoiceReference">The provider invoice identifier.</param>
    /// <param name="cursor">The provider invoice-payment cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider-reported invoice-payment page.</returns>
    /// <exception cref="ArgumentException">The invoice reference or cursor is invalid.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    /// <exception cref="InvoiceAccessException">The invoice is inaccessible to the payer.</exception>
    public async Task<InvoicePaymentPage> ListAsync(Guid accountId, string accessToken, string invoiceReference, string? cursor,
        CancellationToken cancellationToken)
    {
        if (invoiceReference is null || !InvoiceQueryService.IsValidCursor(invoiceReference) || !IsValidCursor(cursor))
            throw new ArgumentException("The invoice reference or payment cursor is invalid.");
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await payments.ListAsync(customer, invoiceReference, cursor, cancellationToken);
    }
}
