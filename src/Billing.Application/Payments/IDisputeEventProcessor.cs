namespace Billing.Application.Payments;

/// <summary>Reconciles supported verified dispute events without granting entitlements.</summary>
public interface IDisputeEventProcessor
{
    /// <summary>Attempts to process at most one eligible event.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The processing outcome.</returns>
    Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken);
}
