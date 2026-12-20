namespace Billing.Application.Payments;

/// <summary>Describes the validated original Checkout data used for an informational comparison.</summary>
/// <param name="Completion">The recorded Checkout association and original proposal.</param>
/// <param name="OriginalLines">Original provider-price quantities aggregated across organizations.</param>
public sealed record CheckoutComparisonBasis(CheckoutCompletion Completion, IReadOnlyList<CheckoutLine> OriginalLines);
