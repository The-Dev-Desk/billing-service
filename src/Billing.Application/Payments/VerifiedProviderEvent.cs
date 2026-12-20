namespace Billing.Application.Payments;

/// <summary>Contains a signature-verified payment-provider event.</summary>
/// <remarks>The payload can contain customer data and must not be logged. Verification does not deduplicate delivery.</remarks>
public sealed class VerifiedProviderEvent
{
    /// <summary>Creates a verified-event envelope.</summary>
    /// <param name="reference">The provider event identifier.</param>
    /// <param name="type">The provider event type.</param>
    /// <param name="occurredAt">The provider-reported creation time.</param>
    /// <param name="payload">The original verified event payload.</param>
    internal VerifiedProviderEvent(string reference, string type, DateTimeOffset occurredAt, string payload)
    {
        Reference = reference;
        Type = type;
        OccurredAt = occurredAt;
        Payload = payload;
    }

    /// <summary>Gets the provider event identifier.</summary>
    public string Reference { get; }

    /// <summary>Gets the provider event type.</summary>
    public string Type { get; }

    /// <summary>Gets the provider-reported creation time.</summary>
    public DateTimeOffset OccurredAt { get; }

    /// <summary>Gets the original verified payload, which may contain sensitive data.</summary>
    public string Payload { get; }
}
