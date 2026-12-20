namespace Billing.Api.Features.BillingAccounts;

/// <summary>Contains proposed checkout purchases.</summary>
/// <param name="Items">The requested organization-module seat purchases.</param>
internal sealed record CheckoutBody(IReadOnlyList<CheckoutPurchaseRequest?>? Items);
