namespace Billing.Application.Payments;

/// <summary>Reconciles supported verified payment intent events without granting entitlements.</summary>
public interface IPaymentIntentEventProcessor
{
    /// <summary>Attempts to process at most one eligible event.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The processing outcome.</returns>
    Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken);
}
