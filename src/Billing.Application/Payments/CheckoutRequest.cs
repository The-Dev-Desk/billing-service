namespace Billing.Application.Payments;

/// <summary>Describes a checkout request whose account, prices, and URLs have been authorized and resolved by the server.</summary>
/// <param name="BillingAccountId">The local paying account.</param>
/// <param name="OperationId">The durable identifier of this checkout attempt.</param>
/// <param name="CustomerReference">The payment provider's customer identifier for the account.</param>
/// <param name="Items">The server-resolved recurring prices and quantities.</param>
/// <param name="SuccessUrl">The trusted HTTPS redirect after checkout.</param>
/// <param name="CancelUrl">The trusted HTTPS redirect when checkout is cancelled.</param>
public sealed record CheckoutRequest(Guid BillingAccountId, Guid OperationId, string CustomerReference,
    IReadOnlyList<CheckoutLine> Items, Uri SuccessUrl, Uri CancelUrl);
