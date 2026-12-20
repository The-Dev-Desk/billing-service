namespace Billing.Application.Payments;

/// <summary>Contains one page of current provider invoices.</summary>
/// <param name="Invoices">The returned invoices.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
public sealed record InvoicePage(IReadOnlyList<InvoiceView> Invoices, string? NextCursor);
