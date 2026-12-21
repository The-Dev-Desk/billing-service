namespace Billing.Infrastructure.Persistence;

/// <summary>Persists one verified Stripe event for later processing.</summary>
internal sealed class StripeWebhookRecord
{
    /// <summary>Gets or sets the Stripe event identifier.</summary>
    public string Reference { get; set; } = string.Empty;

    /// <summary>Gets or sets the Stripe event type.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>Gets or sets the Stripe event creation time.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Gets or sets the time the event was received.</summary>
    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>Gets or sets the original verified payload, which can contain customer data.</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>Gets the database-derived Stripe request idempotency key, when present.</summary>
    public string? RequestIdempotencyKey { get; private set; }

    /// <summary>Gets or sets the processing outcome, or null while the event is pending.</summary>
    public string? ProcessingState { get; set; }

    /// <summary>Gets or sets when successful processing completed.</summary>
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Gets or sets the number of failed processing attempts.</summary>
    public int AttemptCount { get; set; }

    /// <summary>Gets or sets the earliest retry time after a failed attempt.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>Gets or sets the non-sensitive category of the latest processing failure.</summary>
    public string? LastFailureCategory { get; set; }
}
