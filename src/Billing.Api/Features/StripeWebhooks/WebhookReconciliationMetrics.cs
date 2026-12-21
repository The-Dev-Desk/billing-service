using System.Diagnostics.Metrics;
using Billing.Application.Payments;

namespace Billing.Api.Features.StripeWebhooks;

/// <summary>Identifies the supported webhook projections for low-cardinality metrics.</summary>
internal enum WebhookProjection
{
    /// <summary>A refund event.</summary>
    Refund,

    /// <summary>A dispute event.</summary>
    Dispute,

    /// <summary>A Checkout completion event.</summary>
    Checkout
}

/// <summary>Counts committed reconciliation outcomes without provider or customer identifiers.</summary>
internal sealed class WebhookReconciliationMetrics : IDisposable
{
    private readonly Meter meter;
    private readonly Counter<long> attempts;

    /// <summary>Creates the application reconciliation meter.</summary>
    public WebhookReconciliationMetrics() : this(new Meter("Billing.WebhookReconciliation"))
    {
    }

    /// <summary>Creates metrics with an owned meter.</summary>
    /// <param name="meter">The meter to own.</param>
    internal WebhookReconciliationMetrics(Meter meter)
    {
        this.meter = meter ?? throw new ArgumentNullException(nameof(meter));
        attempts = meter.CreateCounter<long>("billing.webhook.reconciliation.attempts", "{attempt}",
            "Committed webhook reconciliation outcomes.");
    }

    /// <summary>Records a committed processing outcome; idle and lock-contention polls are not attempts.</summary>
    /// <param name="projection">The fixed projection category.</param>
    /// <param name="result">The processor result.</param>
    internal void Record(WebhookProjection projection, WebhookEventProcessResult result)
    {
        var outcome = result switch
        {
            WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy => null,
            WebhookEventProcessResult.Refreshed => "processed",
            WebhookEventProcessResult.RetryScheduled => "retry",
            WebhookEventProcessResult.Failed => "failed",
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        var name = projection switch
        {
            WebhookProjection.Refund => "refund",
            WebhookProjection.Dispute => "dispute",
            WebhookProjection.Checkout => "checkout",
            _ => throw new ArgumentOutOfRangeException(nameof(projection))
        };
        if (outcome is not null)
            attempts.Add(1, new KeyValuePair<string, object?>("projection", name), new KeyValuePair<string, object?>("outcome", outcome));
    }

    /// <summary>Disposes the owned meter.</summary>
    public void Dispose() => meter.Dispose();
}
