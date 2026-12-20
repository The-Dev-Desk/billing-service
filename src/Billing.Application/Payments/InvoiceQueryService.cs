using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads provider invoices after checking current payer authority.</summary>
public sealed class InvoiceQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly IInvoiceReader invoices;

    /// <summary>Creates an invoice query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="invoices">The provider invoice reader.</param>
    public InvoiceQueryService(BillingCustomerAccess customers, IInvoiceReader invoices)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.invoices = invoices ?? throw new ArgumentNullException(nameof(invoices));
    }

    /// <summary>Validates an optional invoice pagination cursor.</summary>
    /// <param name="cursor">The provider invoice identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "in_");

    /// <summary>Reads a page of current invoices for an authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cursor">The provider invoice cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider invoice page.</returns>
    /// <exception cref="ArgumentException">The cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<InvoicePage> ListAsync(Guid accountId, string accessToken, string? cursor, CancellationToken cancellationToken)
    {
        if (!IsValidCursor(cursor))
            throw new ArgumentException("The invoice cursor is invalid.", nameof(cursor));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await invoices.ListAsync(customer, cursor, cancellationToken);
    }
}
