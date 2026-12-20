namespace Billing.Application.Payments;

/// <summary>Checks whether a recorded provider Checkout session can safely be replaced.</summary>
public interface ICheckoutReplacementValidator
{
    /// <summary>Requires an expired session without a subscription or provider recovery path.</summary>
    /// <param name="reference">The recorded Checkout session identifier.</param>
    /// <param name="customerReference">The journaled provider customer identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the validation.</returns>
    /// <exception cref="PaymentOperationException">The session cannot safely be replaced.</exception>
    Task EnsureReplaceableAsync(string reference, string customerReference, CancellationToken cancellationToken);
}
