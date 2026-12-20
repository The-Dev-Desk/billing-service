namespace Billing.Application.Payments;

/// <summary>Reads provider invoices for an already-authorized customer.</summary>
public interface IInvoiceReader
{
    /// <summary>Reads a bounded page of invoices for a customer.</summary>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="startingAfter">The provider cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Current provider invoice state.</returns>
    Task<InvoicePage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken);
}
