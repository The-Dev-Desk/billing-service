using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Stripe;

namespace Billing.Infrastructure.Payments;

/// <summary>Describes a point-in-time Stripe subscription and its most recent invoice.</summary>
/// <remarks>This observation does not establish payment for an allocation or authorize access.</remarks>
/// <param name="Subscription">The payer-owned test subscription.</param>
/// <param name="LatestInvoice">The reported latest invoice, or null when Stripe explicitly reports none.</param>
internal sealed record SeatBillingState(SubscriptionView Subscription, InvoiceView? LatestInvoice);

/// <summary>Reads provider billing observations for a future paid-seat workflow.</summary>
/// <remarks>This source is not registered or exposed. Stripe state can change immediately after the read; it is not an entitlement decision.</remarks>
internal sealed class StripeSeatBillingStateSource
{
    private readonly IStripeClient client;

    /// <summary>Creates a test-mode-only Stripe state source.</summary>
    /// <param name="client">The configured Stripe client.</param>
    internal StripeSeatBillingStateSource(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        StripeOperationHelpers.RequireTestClient(client);
    }

    /// <summary>Reads an owned subscription with its expanded latest invoice under a single provider deadline.</summary>
    /// <param name="customerReference">The journaled provider customer.</param>
    /// <param name="subscriptionReference">The recorded provider subscription.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The provider observation, not an access grant.</returns>
    internal async Task<SeatBillingState> GetAsync(string customerReference, string subscriptionReference, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(customerReference) || customerReference != customerReference.Trim())
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(subscriptionReference));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        Subscription subscription;
        try
        {
            subscription = await new SubscriptionService(client).GetAsync(subscriptionReference,
                new SubscriptionGetOptions { Expand = ["latest_invoice"] }, cancellationToken: timeout.Token);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && exception.StripeError?.Code == "resource_missing")
        {
            throw new SubscriptionAccessException();
        }
        if (!string.Equals(subscription.Id, subscriptionReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned a different subscription than requested.");
        if (!string.Equals(subscription.CustomerId, customerReference, StringComparison.Ordinal))
            throw new SubscriptionAccessException();
        var view = StripeSubscriptionReader.Map(subscription);
        if (subscription.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw || !raw.TryGetProperty("latest_invoice", out var latest))
            throw new InvalidOperationException("Stripe returned a subscription without a latest invoice observation.");
        if (latest.ValueKind == JsonValueKind.Null)
            return new SeatBillingState(view, null);
        if (latest.ValueKind != JsonValueKind.Object || subscription.LatestInvoice is not { } invoice ||
            !string.Equals(invoice.CustomerId, customerReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned an incomplete or mismatched latest invoice.");
        var mapped = StripeInvoiceReader.Map(invoice);
        if (!string.Equals(mapped.SubscriptionReference, subscriptionReference, StringComparison.Ordinal))
            throw new InvalidOperationException("Stripe returned a latest invoice without the expected subscription association.");
        return new SeatBillingState(view, mapped);
    }
}
