namespace Billing.Application.Payments;

/// <summary>Reads the original price quantities for a recorded Checkout completion.</summary>
public interface ICheckoutComparisonReader
{
    /// <summary>Finds the matching recorded Checkout association and original price quantities.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="customerReference">The payer's journaled provider customer.</param>
    /// <param name="sessionReference">The Checkout session identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The validated comparison basis, or null if unavailable.</returns>
    Task<CheckoutComparisonBasis?> FindAsync(Guid accountId, string customerReference, string sessionReference, CancellationToken cancellationToken);
}
