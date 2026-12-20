namespace Billing.Application.Payments;

/// <summary>Describes a provider-reported payment allocation to an invoice, not a complete payment ledger.</summary>
/// <param name="Reference">The provider invoice-payment identifier.</param>
/// <param name="Status">The provider allocation status.</param>
/// <param name="Currency">The provider currency.</param>
/// <param name="AmountRequested">The amount requested in the smallest currency unit.</param>
/// <param name="AmountPaid">The amount credited when supplied, or null.</param>
/// <param name="PaymentType">The provider payment object type.</param>
/// <param name="PaymentReference">The associated payment object identifier.</param>
/// <param name="CreatedAt">When the provider created the allocation.</param>
public sealed record InvoicePaymentView(string Reference, string Status, string Currency, long AmountRequested, long? AmountPaid,
    string PaymentType, string PaymentReference, DateTimeOffset CreatedAt);
