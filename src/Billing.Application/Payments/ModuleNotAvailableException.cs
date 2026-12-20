namespace Billing.Application.Payments;

/// <summary>Indicates that a requested module is not in the server-side checkout catalog.</summary>
public sealed class ModuleNotAvailableException : Exception
{
    /// <summary>Creates a non-disclosing catalog error.</summary>
    public ModuleNotAvailableException() : base("The selected module is not available for checkout.")
    {
    }
}
