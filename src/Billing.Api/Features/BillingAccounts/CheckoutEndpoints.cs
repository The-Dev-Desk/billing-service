using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Billing.Infrastructure.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using StripeClient = Stripe.StripeClient;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers the opt-in development-only Stripe Checkout endpoint.</summary>
internal static class CheckoutEndpoints
{
    /// <summary>Registers checkout dependencies without enabling a route.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDevelopmentCheckoutServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IExternalOperationJournal, ExternalOperationJournal>();
        builder.Services.AddScoped<ICheckoutReplacementJournal, ExternalOperationJournal>();
        builder.Services.AddScoped<ICheckoutSessionLookup, ExternalOperationJournal>();
        builder.Services.AddScoped<ICheckoutProposalReader, CheckoutProposalReader>();
        builder.Services.AddScoped<ICheckoutCompletionReader, CheckoutCompletionReader>();
        builder.Services.AddScoped<ICheckoutComparisonReader, CheckoutCompletionReader>();
        builder.Services.AddScoped<ISeatAssignmentStore, SeatAssignmentStore>();
        builder.Services.AddScoped<ISubscriptionChangeJournal, SubscriptionChangeJournal>();
        builder.Services.AddScoped<ISubscriptionChangeStatusReader, SubscriptionChangeStatusReader>();
        builder.Services.AddScoped<ISubscriptionChangeInvoiceEventReader, StripeSubscriptionChangeInvoiceEventReader>();
        builder.Services.AddScoped<IRefundSnapshotReader, RefundSnapshotReader>();
        builder.Services.AddScoped<IDisputeSnapshotReader, DisputeSnapshotReader>();
        builder.Services.AddScoped<BillingCustomerAccess>();
        builder.Services.AddSingleton<CheckoutCatalog>(services => CreateCatalog(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton<Stripe.IStripeClient>(services => new StripeClient(services.GetRequiredService<IConfiguration>()["Billing:Stripe:SecretKey"]));
        builder.Services.AddSingleton<IPaymentGateway, StripePaymentGateway>();
        builder.Services.AddSingleton<ISubscriptionCancellationGateway, StripeCancellationPortalGateway>();
        builder.Services.AddSingleton<ICheckoutPriceValidator, StripeCheckoutPriceValidator>();
        builder.Services.AddSingleton<ICheckoutReplacementValidator, StripeCheckoutReplacementValidator>();
        builder.Services.AddSingleton<ICheckoutStatusSource, StripeCheckoutStatusSource>();
        builder.Services.AddSingleton<ISubscriptionReader, StripeSubscriptionReader>();
        builder.Services.AddSingleton<IInvoiceReader, StripeInvoiceReader>();
        builder.Services.AddSingleton<ISubscriptionChangeInvoiceSource, StripeSubscriptionChangeInvoiceSource>();
        builder.Services.AddSingleton<IInvoicePaymentReader, StripeInvoicePaymentReader>();
        builder.Services.AddSingleton<ISubscriptionChangePreviewSource, StripeSubscriptionChangePreviewSource>();
        builder.Services.AddSingleton<IPaymentIntentReader, StripePaymentIntentReader>();
        builder.Services.AddScoped<CheckoutService>();
        builder.Services.AddScoped<CheckoutValidationService>();
        builder.Services.AddScoped<CheckoutModuleCatalogService>();
        builder.Services.AddScoped<CheckoutStatusService>();
        builder.Services.AddScoped<CheckoutProposalService>();
        builder.Services.AddScoped<CheckoutRecoveryService>();
        builder.Services.AddScoped<CheckoutCompletionService>();
        builder.Services.AddScoped<SeatAssignmentService>();
        builder.Services.AddScoped<CheckoutQuantityComparisonService>();
        builder.Services.AddScoped<SubscriptionChangePreviewService>();
        builder.Services.AddScoped<SubscriptionChangeStatusService>();
        builder.Services.AddScoped<SubscriptionChangeQuantityComparisonService>();
        builder.Services.AddScoped<SubscriptionQueryService>();
        builder.Services.AddScoped<InvoiceQueryService>();
        builder.Services.AddScoped<InvoicePaymentQueryService>();
        builder.Services.AddScoped<PaymentIntentQueryService>();
        builder.Services.AddScoped<RefundQueryService>();
        builder.Services.AddScoped<DisputeQueryService>();
    }

    /// <summary>Maps the test-mode checkout route when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    /// <exception cref="InvalidOperationException">The configured Stripe key or checkout catalog is unsafe.</exception>
    internal static void MapDevelopmentCheckout(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Checkout:Enabled"))
        {
            if (app.Configuration.GetValue<bool>("Billing:CheckoutValidation:Enabled"))
                throw new InvalidOperationException("Checkout validation requires development Checkout.");
            if (app.Configuration.GetValue<bool>("Billing:ChangePreviews:Enabled"))
                throw new InvalidOperationException("Subscription change previews require development Checkout.");
            if (app.Configuration.GetValue<bool>("Billing:ChangeQueries:Enabled"))
                throw new InvalidOperationException("Subscription change queries require development Checkout.");
            if (app.Configuration.GetValue<bool>("Billing:SeatAssignments:Enabled"))
                throw new InvalidOperationException("Seat assignments require development Checkout.");
            return;
        }
        RequireTestStripeKey(app.Configuration);
        app.Services.GetRequiredService<CheckoutCatalog>();
        routes.MapPost("/{accountId:guid}/checkout", StartAsync).WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapGet("/{accountId:guid}/checkout/modules", ListModulesAsync);
        if (app.Configuration.GetValue<bool>("Billing:CheckoutValidation:Enabled"))
            routes.MapPost("/{accountId:guid}/checkout/validate", ValidateCheckoutAsync).WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapPost("/{accountId:guid}/checkout/replacements/{previousReference}", ReplaceAsync).WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapGet("/{accountId:guid}/checkout", StatusAsync);
        routes.MapGet("/{accountId:guid}/checkout/proposal", ProposalAsync);
        routes.MapPost("/{accountId:guid}/checkout/operations/{operationId:guid}/resume", ResumeAsync)
            .WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapGet("/{accountId:guid}/checkout/completions/{sessionReference}", CompletionAsync);
        routes.MapGet("/{accountId:guid}/checkout/completions/{sessionReference}/quantity-comparison", CompareQuantitiesAsync);
        if (app.Configuration.GetValue<bool>("Billing:ChangePreviews:Enabled"))
            routes.MapPost("/{accountId:guid}/checkout/completions/{sessionReference}/change-preview", PreviewChangeAsync)
                .WithMetadata(new RequestSizeLimitAttribute(16384));
        if (app.Configuration.GetValue<bool>("Billing:ChangeQueries:Enabled"))
        {
            routes.MapGet("/{accountId:guid}/checkout/completions/{sessionReference}/changes/{operationId:guid}", ChangeStatusAsync);
            routes.MapGet("/{accountId:guid}/checkout/completions/{sessionReference}/changes/{operationId:guid}/quantity-comparison", CompareChangeQuantitiesAsync);
        }
    }

    /// <summary>Rejects missing or non-test Stripe credentials for development payment routes.</summary>
    /// <param name="configuration">The API configuration.</param>
    /// <exception cref="InvalidOperationException">The Stripe key is missing or not test-mode.</exception>
    internal static void RequireTestStripeKey(IConfiguration configuration)
    {
        var key = configuration["Billing:Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length <= 8 || key.Any(char.IsWhiteSpace) ||
            !(key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal)))
            throw new InvalidOperationException("Development payment routes require a Stripe test-mode secret or restricted key.");
    }

    private static CheckoutCatalog CreateCatalog(IConfiguration configuration)
    {
        var success = configuration["Billing:Checkout:SuccessUrl"];
        var cancel = configuration["Billing:Checkout:CancelUrl"];
        if (!Uri.TryCreate(success, UriKind.Absolute, out var successUrl) || !Uri.TryCreate(cancel, UriKind.Absolute, out var cancelUrl))
            throw new InvalidOperationException("Checkout requires configured HTTPS success and cancellation URLs.");
        var prices = configuration.GetSection("Billing:Checkout:Prices").GetChildren()
            .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty));
        return new CheckoutCatalog(prices, successUrl, cancelUrl);
    }

    private static async Task<IResult> StartAsync(HttpContext context, Guid accountId, CheckoutBody body,
        CheckoutService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
        => await StartOrReplaceAsync(context, accountId, body, service, loggerFactory, null, cancellationToken);

    private static async Task<IResult> ValidateCheckoutAsync(HttpContext context, Guid accountId, CheckoutBody body,
        CheckoutValidationService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !TryReadPurchases(accountId, body, out var purchases))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            await service.ValidateAsync(accountId, purchases, token, cancellationToken);
            return Results.NoContent();
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ListModulesAsync(HttpContext context, Guid accountId, CheckoutModuleCatalogService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !BillingAccountEndpoints.TryGetCursor(context, CheckoutCatalog.IsValidModuleCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListAsync(accountId, cursor, token, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ReplaceAsync(HttpContext context, Guid accountId, string previousReference, CheckoutBody body,
        CheckoutService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!ProviderCursor.IsValid(previousReference, "cs_test_"))
            return Results.BadRequest();
        return await StartOrReplaceAsync(context, accountId, body, service, loggerFactory, previousReference, cancellationToken);
    }

    private static async Task<IResult> StartOrReplaceAsync(HttpContext context, Guid accountId, CheckoutBody body,
        CheckoutService service, ILoggerFactory loggerFactory, string? previousReference, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var keys = context.Request.Headers["Idempotency-Key"];
        if (accountId == Guid.Empty || keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var operationId) || operationId == Guid.Empty ||
            !TryReadPurchases(accountId, body, out var purchases))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();

        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var session = previousReference is null
                ? await service.StartAsync(accountId, operationId, purchases, token, cancellationToken)
                : await service.ReplaceAsync(accountId, operationId, purchases, token, previousReference, cancellationToken);
            return Results.Ok(session);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> CompareChangeQuantitiesAsync(HttpContext context, Guid accountId, string sessionReference, Guid operationId,
        SubscriptionChangeQuantityComparisonService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || operationId == Guid.Empty || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.CompareAsync(accountId, sessionReference, operationId, token, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ChangeStatusAsync(HttpContext context, Guid accountId, string sessionReference, Guid operationId,
        SubscriptionChangeStatusService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || operationId == Guid.Empty || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.GetAsync(accountId, sessionReference, operationId, token, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> PreviewChangeAsync(HttpContext context, Guid accountId, string sessionReference, CheckoutBody body,
        SubscriptionChangePreviewService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !ProviderCursor.IsValid(sessionReference, "cs_test_") || !TryReadPurchases(accountId, body, out var purchases))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.PreviewAsync(accountId, sessionReference, purchases, token, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }, context, loggerFactory, cancellationToken);
    }

    private static bool TryReadPurchases(Guid accountId, CheckoutBody body, out ModulePurchase[] purchases)
    {
        purchases = [];
        if (body.Items is null || body.Items.Count == 0 || body.Items.Count > CheckoutDraft.MaximumItems || body.Items.Any(item => item is null))
            return false;
        try
        {
            var result = body.Items.Select(item => new ModulePurchase(item!.OrganizationId, item.ModuleCode!, item.Seats)).ToArray();
            _ = new CheckoutDraft(accountId, result);
            purchases = result;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task<IResult> StatusAsync(HttpContext context, Guid accountId, CheckoutStatusService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var status = await service.GetAsync(accountId, token, cancellationToken);
            return status is null ? Results.NotFound() : Results.Ok(status);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ProposalAsync(HttpContext context, Guid accountId, CheckoutProposalService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var proposal = await service.GetAsync(accountId, token, cancellationToken);
            return proposal is null ? Results.NotFound() : Results.Ok(proposal);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ResumeAsync(HttpContext context, Guid accountId, Guid operationId, CheckoutRecoveryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || operationId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var session = await service.ResumeAsync(accountId, operationId, token, cancellationToken);
            return session is null ? Results.NotFound() : Results.Ok(session);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> CompletionAsync(HttpContext context, Guid accountId, string sessionReference,
        CheckoutCompletionService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var completion = await service.GetAsync(accountId, sessionReference, token, cancellationToken);
            return completion is null ? Results.NotFound() : Results.Ok(completion);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> CompareQuantitiesAsync(HttpContext context, Guid accountId, string sessionReference,
        CheckoutQuantityComparisonService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.CompareAsync(accountId, sessionReference, token, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }, context, loggerFactory, cancellationToken);
    }
}
