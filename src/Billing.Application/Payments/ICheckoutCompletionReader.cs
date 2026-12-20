namespace Billing.Application.Payments;

/// <summary>Reads a reconciled Checkout completion for one payer and provider customer.</summary>
public interface ICheckoutCompletionReader
{
    /// <summary>Finds the matching recorded Checkout association.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="customerReference">The payer's journaled provider customer.</param>
    /// <param name="sessionReference">The Checkout session identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded association, or null if unavailable.</returns>
    Task<CheckoutCompletion?> FindAsync(Guid accountId, string customerReference, string sessionReference, CancellationToken cancellationToken);
}
