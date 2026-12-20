namespace Billing.Application.Payments;

/// <summary>Describes whether an event was added to the durable inbox.</summary>
public enum WebhookEnqueueResult
{
    /// <summary>The event was durably recorded for later processing.</summary>
    Recorded,

    /// <summary>The identical event had already been recorded.</summary>
    AlreadyRecorded
}
