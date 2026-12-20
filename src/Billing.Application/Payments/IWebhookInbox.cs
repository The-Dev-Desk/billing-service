namespace Billing.Application.Payments;

/// <summary>Durably records verified payment-provider events before processing.</summary>
public interface IWebhookInbox
{
    /// <summary>Records a verified event or recognizes an identical previous delivery.</summary>
    /// <param name="providerEvent">The event verified for the configured provider and environment.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the event was recorded by this call or was already present.</returns>
    /// <remarks>Acknowledging receipt does not mean an event has been processed.</remarks>
    Task<WebhookEnqueueResult> RecordAsync(VerifiedProviderEvent providerEvent, CancellationToken cancellationToken);
}
