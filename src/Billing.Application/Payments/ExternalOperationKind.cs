namespace Billing.Application.Payments;

/// <summary>Identifies a provider operation that must be durably coordinated.</summary>
public enum ExternalOperationKind
{
    /// <summary>Creates the payer's Stripe customer.</summary>
    Customer = 1,

    /// <summary>Creates the payer's first hosted subscription checkout.</summary>
    Checkout = 2
}
