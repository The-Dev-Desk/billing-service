namespace Billing.Application.Payments;

/// <summary>Describes the outcome of one webhook event processing attempt.</summary>
public enum WebhookEventProcessResult
{
    /// <summary>No eligible event was available.</summary>
    Idle,

    /// <summary>Another processor holds the database coordination lock.</summary>
    Busy,

    /// <summary>The provider state was refreshed and recorded.</summary>
    Refreshed,

    /// <summary>The event remains pending for a later retry.</summary>
    RetryScheduled,

    /// <summary>The event needs operator investigation.</summary>
    Failed
}
