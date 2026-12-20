namespace Billing.Application.Payments;

/// <summary>Contains one bounded provider invoice-payment page.</summary>
/// <param name="Payments">The provider-reported invoice payments.</param>
/// <param name="NextCursor">The next page cursor, or null when no further page is reported.</param>
public sealed record InvoicePaymentPage(IReadOnlyList<InvoicePaymentView> Payments, string? NextCursor);
