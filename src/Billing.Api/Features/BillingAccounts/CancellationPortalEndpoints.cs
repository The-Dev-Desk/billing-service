using Billing.Application.Payments;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers the opt-in development-only subscription cancellation portal endpoint.</summary>
internal static class CancellationPortalEndpoints
{
    /// <summary>Registers cancellation portal dependencies without enabling a route.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDevelopmentCancellationPortalServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<CancellationPortalSettings>(services =>
        {
            var configuration = services.GetRequiredService<IConfiguration>();
            if (!Uri.TryCreate(configuration["Billing:Cancellation:ReturnUrl"], UriKind.Absolute, out var returnUrl))
                throw new InvalidOperationException("The cancellation portal requires a configured HTTPS return URL.");
            return new CancellationPortalSettings(configuration["Billing:Cancellation:Configuration"] ?? string.Empty, returnUrl);
        });
        builder.Services.AddScoped<CancellationPortalService>();
    }

    /// <summary>Maps the restricted test-mode cancellation route when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentCancellationPortal(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Cancellation:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        app.Services.GetRequiredService<CancellationPortalSettings>();
        routes.MapPost("/{accountId:guid}/subscriptions/{subscriptionReference}/cancellation-session", CreateAsync)
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> CreateAsync(HttpContext context, Guid accountId, string subscriptionReference,
        CancellationPortalService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.CreateAsync(accountId, subscriptionReference, token, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }
}
