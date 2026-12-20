using Billing.Application.Payments;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers opt-in development-only payment intent queries.</summary>
internal static class PaymentIntentEndpoints
{
    /// <summary>Maps the test-mode payment intent query when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentPaymentIntents(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:PaymentIntents:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        routes.MapGet("/{accountId:guid}/payment-intents", ListAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext context, Guid accountId, PaymentIntentQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !BillingAccountEndpoints.TryGetCursor(context, PaymentIntentQueryService.IsValidCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListAsync(accountId, token, cursor, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }
}
