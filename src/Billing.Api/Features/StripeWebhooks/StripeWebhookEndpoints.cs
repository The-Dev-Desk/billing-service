using System.Text;
using Billing.Api.Features.BillingAccounts;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Billing.Infrastructure.Persistence;
using Stripe;

namespace Billing.Api.Features.StripeWebhooks;

/// <summary>Registers a development-only Stripe webhook inbox endpoint.</summary>
internal static class StripeWebhookEndpoints
{
    private const int MaximumBodyBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Registers webhook dependencies without enabling the endpoint.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDevelopmentStripeWebhookServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IWebhookVerifier>(services => new StripeWebhookVerifier(
            services.GetRequiredService<IConfiguration>()["Billing:Stripe:WebhookSecret"]!, false));
        builder.Services.AddScoped<IWebhookInbox, StripeWebhookInbox>();
        builder.Services.AddSingleton<ISubscriptionStateSource, StripeSubscriptionStateSource>();
        builder.Services.AddSingleton<IInvoiceStateSource, StripeInvoiceStateSource>();
        builder.Services.AddSingleton<IPaymentIntentStateSource, StripePaymentIntentStateSource>();
        builder.Services.AddSingleton<IRefundStateSource, StripeRefundStateSource>();
        builder.Services.AddSingleton<IDisputeStateSource, StripeDisputeStateSource>();
        builder.Services.AddScoped<ISubscriptionEventProcessor, SubscriptionEventProcessor>();
        builder.Services.AddScoped<IInvoiceEventProcessor, InvoiceEventProcessor>();
        builder.Services.AddScoped<IPaymentIntentEventProcessor, PaymentIntentEventProcessor>();
        builder.Services.AddScoped<IRefundEventProcessor, RefundEventProcessor>();
        builder.Services.AddScoped<IDisputeEventProcessor, DisputeEventProcessor>();
        builder.Services.AddScoped<ICheckoutCompletionEventProcessor, CheckoutCompletionEventProcessor>();
        builder.Services.AddHostedService<WebhookReconciliationWorker>();
    }

    /// <summary>Maps the development-only signed Stripe event receiver when explicitly enabled.</summary>
    /// <param name="app">The API application.</param>
    /// <exception cref="InvalidOperationException">The configuration is unsafe or incomplete.</exception>
    internal static void MapDevelopmentStripeWebhook(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>("Billing:WebhookProcessing:Enabled"))
        {
            if (!app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("Billing:Webhooks:Enabled") ||
                !app.Configuration.GetValue<bool>("Billing:Accounts:Enabled"))
                throw new InvalidOperationException("Subscription reconciliation requires Development webhook and payer endpoints.");
            CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        }
        if (!app.Configuration.GetValue<bool>("Billing:Webhooks:Enabled"))
            return;
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException("Stripe webhook ingestion is only available in Development until event processing is implemented.");
        if (app.Configuration.GetValue<bool?>("Billing:Stripe:LiveMode") != false)
            throw new InvalidOperationException("Development webhook ingestion requires Billing:Stripe:LiveMode=false.");

        var secret = app.Configuration["Billing:Stripe:WebhookSecret"];
        var connection = app.Configuration.GetConnectionString("Billing");
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Development webhook ingestion requires a signing secret and Billing database connection.");

        app.MapPost("/v1/webhooks/stripe", ReceiveAsync)
            .ExcludeFromDescription();
    }

    private static async Task<IResult> ReceiveAsync(HttpContext context, IWebhookVerifier verifier,
        IWebhookInbox inbox, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        var signature = context.Request.Headers["Stripe-Signature"];
        if (signature.Count != 1 || string.IsNullOrWhiteSpace(signature[0]) || signature[0]!.Length > 8192)
            return Results.BadRequest();
        if (context.Request.ContentLength > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        var buffer = new byte[MaximumBodyBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await context.Request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
                break;
            length += read;
        }
        if (length > MaximumBodyBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        VerifiedProviderEvent providerEvent;
        try
        {
            var payload = StrictUtf8.GetString(buffer, 0, length);
            providerEvent = verifier.Verify(payload, signature[0]!);
        }
        catch (Exception exception) when (exception is StripeException or ArgumentException or InvalidOperationException)
        {
            loggerFactory.CreateLogger("StripeWebhooks").LogWarning("Stripe webhook verification failed.");
            return Results.BadRequest();
        }

        await inbox.RecordAsync(providerEvent, cancellationToken);
        return Results.Ok();
    }
}
