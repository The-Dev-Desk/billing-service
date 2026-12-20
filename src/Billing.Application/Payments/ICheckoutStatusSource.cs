namespace Billing.Application.Payments;

/// <summary>Reads the current provider state of a recorded Checkout session.</summary>
public interface ICheckoutStatusSource
{
    /// <summary>Retrieves a session belonging to the expected customer.</summary>
    /// <param name="reference">The provider session identifier.</param>
    /// <param name="customerReference">The expected provider customer identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current session status.</returns>
    Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken);
}
