namespace Billing.Application.Payments;

/// <summary>Indicates that configured Checkout prices are incompatible with recurring seat billing.</summary>
public sealed class CheckoutPriceConfigurationException : Exception
{
    /// <summary>Creates a non-sensitive price configuration error.</summary>
    public CheckoutPriceConfigurationException() : base("Checkout prices are unavailable or incompatible with recurring seat billing.")
    {
    }
}
