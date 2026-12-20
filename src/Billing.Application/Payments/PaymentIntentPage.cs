namespace Billing.Application.Payments;

/// <summary>Contains one page of current provider payment intents.</summary>
/// <param name="PaymentIntents">The returned payment intents.</param>
/// <param name="NextCursor">The cursor for the next page, or null when there are no more results.</param>
public sealed record PaymentIntentPage(IReadOnlyList<PaymentIntentView> PaymentIntents, string? NextCursor);
