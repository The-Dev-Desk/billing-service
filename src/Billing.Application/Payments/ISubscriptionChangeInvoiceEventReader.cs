namespace Billing.Application.Payments;

/// <summary>Reads stored invoice-created event correlations for a subscription change.</summary>
/// <remarks>Callers must authorize the payer and all affected organizations before reading. An observation does not establish payment or application.</remarks>
public interface ISubscriptionChangeInvoiceEventReader
{
    /// <summary>Reads invoice references from at most two matching verified inbox events.</summary>
    /// <param name="accountId">The authorized billing account.</param>
    /// <param name="operationId">The journaled operation identifier.</param>
    /// <param name="customerReference">The journaled Stripe customer.</param>
    /// <param name="subscriptionReference">The journaled Stripe subscription.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>Up to two matching invoice references; an empty result does not prove that no invoice exists.</returns>
    Task<IReadOnlyList<string>> FindAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference, CancellationToken cancellationToken);
}
