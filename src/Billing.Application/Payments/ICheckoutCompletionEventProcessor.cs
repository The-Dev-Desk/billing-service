namespace Billing.Application.Payments;

/// <summary>Processes verified Checkout completion events into durable associations.</summary>
public interface ICheckoutCompletionEventProcessor
{
    /// <summary>Processes one eligible Checkout completion event.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The processing outcome.</returns>
    Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken);
}
