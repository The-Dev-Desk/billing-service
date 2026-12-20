using System.Data.Common;
using Billing.Application.Payments;

namespace Billing.Api.Features.StripeWebhooks;

/// <summary>Runs the opt-in development webhook reconciliation loop.</summary>
internal sealed class WebhookReconciliationWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private readonly IServiceScopeFactory scopes;
    private readonly IConfiguration configuration;
    private readonly ILogger<WebhookReconciliationWorker> logger;

    /// <summary>Creates a webhook reconciliation worker.</summary>
    /// <param name="scopes">The service scope factory.</param>
    /// <param name="configuration">The API configuration.</param>
    /// <param name="logger">The worker logger.</param>
    public WebhookReconciliationWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<WebhookReconciliationWorker> logger)
    {
        this.scopes = scopes;
        this.configuration = configuration;
        this.logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("Billing:WebhookProcessing:Enabled"))
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var subscriptions = scope.ServiceProvider.GetRequiredService<ISubscriptionEventProcessor>();
                var invoices = scope.ServiceProvider.GetRequiredService<IInvoiceEventProcessor>();
                var paymentIntents = scope.ServiceProvider.GetRequiredService<IPaymentIntentEventProcessor>();
                var refunds = scope.ServiceProvider.GetRequiredService<IRefundEventProcessor>();
                var disputes = scope.ServiceProvider.GetRequiredService<IDisputeEventProcessor>();
                var checkouts = scope.ServiceProvider.GetRequiredService<ICheckoutCompletionEventProcessor>();
                var subscriptionResult = await subscriptions.ProcessNextAsync(stoppingToken);
                LogOutcome(subscriptionResult, "subscription");
                var invoiceResult = await invoices.ProcessNextAsync(stoppingToken);
                LogOutcome(invoiceResult, "invoice");
                var paymentIntentResult = await paymentIntents.ProcessNextAsync(stoppingToken);
                LogOutcome(paymentIntentResult, "payment intent");
                var refundResult = await refunds.ProcessNextAsync(stoppingToken);
                LogOutcome(refundResult, "refund");
                var disputeResult = await disputes.ProcessNextAsync(stoppingToken);
                LogOutcome(disputeResult, "dispute");
                var checkoutResult = await checkouts.ProcessNextAsync(stoppingToken);
                LogOutcome(checkoutResult, "checkout completion");
                if ((subscriptionResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy) &&
                    (invoiceResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy) &&
                    (paymentIntentResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy) &&
                    (refundResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy) &&
                    (disputeResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy) &&
                    (checkoutResult is WebhookEventProcessResult.Idle or WebhookEventProcessResult.Busy))
                    await Task.Delay(PollInterval, stoppingToken);
            }
            catch (DbException exception) when (exception.IsTransient && !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Webhook reconciliation encountered a transient database failure and will retry.");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    private void LogOutcome(WebhookEventProcessResult result, string projection)
    {
        if (result == WebhookEventProcessResult.Failed)
            logger.LogError("A {Projection} webhook could not be reconciled and requires investigation.", projection);
        else if (result == WebhookEventProcessResult.RetryScheduled)
            logger.LogWarning("A {Projection} webhook reconciliation will be retried.", projection);
    }
}
