using System.Net;
using System.Text.Json;
using Billing.Application.Payments;
using Stripe;
using Portal = Stripe.BillingPortal;

namespace Billing.Infrastructure.Payments;

/// <summary>Creates restricted Stripe cancellation portal sessions for owned subscriptions.</summary>
public sealed class StripeCancellationPortalGateway : ISubscriptionCancellationGateway
{
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);
    private readonly IStripeClient client;

    /// <summary>Creates a gateway for the configured Stripe account.</summary>
    /// <param name="client">The Stripe client.</param>
    public StripeCancellationPortalGateway(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<HostedSession> CreateAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
        string configurationReference, Uri returnUrl, CancellationToken cancellationToken)
    {
        StripeOperationHelpers.ValidateIdentifiers(accountId, operationId);
        StripeOperationHelpers.RequireInput(customerReference, nameof(customerReference));
        if (subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("A valid subscription reference is required.", nameof(subscriptionReference));
        if (string.IsNullOrWhiteSpace(configurationReference) || !ProviderCursor.IsValid(configurationReference, "bpc_"))
            throw new ArgumentException("A valid portal configuration reference is required.", nameof(configurationReference));
        StripeOperationHelpers.ValidateUrl(returnUrl, nameof(returnUrl));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);

        Subscription subscription;
        try
        {
            subscription = await new SubscriptionService(client).GetAsync(subscriptionReference, cancellationToken: timeout.Token);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound && exception.StripeError?.Code == "resource_missing")
        {
            throw new SubscriptionAccessException();
        }
        if (!string.Equals(subscription.Id, subscriptionReference, StringComparison.Ordinal) || StripeResponseFields.RequiredBoolean(subscription, "livemode"))
            throw new InvalidOperationException("Stripe returned an invalid subscription.");
        if (!string.Equals(subscription.CustomerId, customerReference, StringComparison.Ordinal))
            throw new SubscriptionAccessException();
        if (subscription.Status is "canceled" or "incomplete_expired")
            throw new SubscriptionCancellationUnavailableException();
        if (subscription.Status is not ("trialing" or "active" or "past_due" or "unpaid" or "paused" or "incomplete"))
            throw new InvalidOperationException("Stripe returned an unsupported subscription status.");

        Portal.Configuration configuration;
        try
        {
            configuration = await new Portal.ConfigurationService(client).GetAsync(configurationReference, cancellationToken: timeout.Token);
        }
        catch (StripeException exception) when (exception.HttpStatusCode == HttpStatusCode.NotFound)
        {
            throw new CancellationPortalConfigurationException();
        }
        try
        {
            if (!string.Equals(configuration.Id, configurationReference, StringComparison.Ordinal) || !StripeResponseFields.RequiredBoolean(configuration, "active") ||
                StripeResponseFields.RequiredBoolean(configuration, "livemode") || configuration.Features?.SubscriptionCancel is not { } cancellation ||
                configuration.RawJsonElement is not { ValueKind: JsonValueKind.Object } raw ||
                !raw.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Object ||
                !features.TryGetProperty("subscription_cancel", out var cancel) || !StripeResponseFields.RequiredBoolean(cancel, "enabled") ||
                cancellation.Mode != "at_period_end" || cancellation.ProrationBehavior != "none")
                throw new CancellationPortalConfigurationException();
        }
        catch (InvalidOperationException)
        {
            throw new CancellationPortalConfigurationException();
        }

        var session = await new Portal.SessionService(client).CreateAsync(new Portal.SessionCreateOptions
        {
            Customer = customerReference,
            Configuration = configurationReference,
            ReturnUrl = returnUrl.OriginalString,
            FlowData = new Portal.SessionFlowDataOptions
            {
                Type = "subscription_cancel",
                SubscriptionCancel = new Portal.SessionFlowDataSubscriptionCancelOptions { Subscription = subscriptionReference },
                AfterCompletion = new Portal.SessionFlowDataAfterCompletionOptions
                {
                    Type = "redirect",
                    Redirect = new Portal.SessionFlowDataAfterCompletionRedirectOptions { ReturnUrl = returnUrl.OriginalString }
                }
            }
        }, StripeOperationHelpers.Request("cancellation", accountId, operationId), timeout.Token);
        return StripeOperationHelpers.Hosted(session.Id, session.Url);
    }
}
