using Billing.Application.Payments;
using Microsoft.AspNetCore.Mvc;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers the opt-in development-only payment-method update endpoint.</summary>
internal static class PaymentMethodPortalEndpoints
{
    /// <summary>Registers payment-method portal dependencies without enabling a route.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDevelopmentPaymentMethodPortalServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<PaymentMethodPortalSettings>(services =>
        {
            var configuration = services.GetRequiredService<IConfiguration>();
            if (!Uri.TryCreate(configuration["Billing:Portal:ReturnUrl"], UriKind.Absolute, out var returnUrl))
                throw new InvalidOperationException("The payment-method portal requires a configured HTTPS return URL.");
            return new PaymentMethodPortalSettings(configuration["Billing:Portal:Configuration"] ?? string.Empty, returnUrl);
        });
        builder.Services.AddScoped<PaymentMethodPortalService>();
    }

    /// <summary>Maps the restricted test-mode portal route when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentPaymentMethodPortal(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Portal:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        app.Services.GetRequiredService<PaymentMethodPortalSettings>();
        routes.MapPost("/{accountId:guid}/payment-method-session", CreateAsync).WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> CreateAsync(HttpContext context, Guid accountId, PaymentMethodPortalService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.CreateAsync(accountId, token, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }
}
