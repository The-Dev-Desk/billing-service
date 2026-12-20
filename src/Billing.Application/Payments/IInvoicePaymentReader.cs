namespace Billing.Application.Payments;

/// <summary>Reads provider-reported payments allocated to an invoice.</summary>
public interface IInvoicePaymentReader
{
    /// <summary>Reads one page after verifying the invoice belongs to the provider customer.</summary>
    /// <param name="customerReference">The payer's provider customer identifier.</param>
    /// <param name="invoiceReference">The provider invoice identifier.</param>
    /// <param name="startingAfter">The provider cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The provider invoice-payment page.</returns>
    Task<InvoicePaymentPage> ListAsync(string customerReference, string invoiceReference, string? startingAfter, CancellationToken cancellationToken);
}
