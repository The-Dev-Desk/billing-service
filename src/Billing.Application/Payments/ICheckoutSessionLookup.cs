namespace Billing.Application.Payments;

/// <summary>Finds a payer's durably recorded Checkout session.</summary>
public interface ICheckoutSessionLookup
{
    /// <summary>Finds the completed current Checkout session reference for a payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The recorded session reference, or null if none has been recorded.</returns>
    Task<string?> FindCompletedSessionAsync(Guid accountId, CancellationToken cancellationToken);
}
