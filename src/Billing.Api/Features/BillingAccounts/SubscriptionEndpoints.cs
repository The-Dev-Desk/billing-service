using Billing.Application.Payments;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers opt-in development-only subscription queries.</summary>
internal static class SubscriptionEndpoints
{
    /// <summary>Maps the test-mode subscription query when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentSubscriptions(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Subscriptions:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        routes.MapGet("/{accountId:guid}/subscriptions", ListAsync);
        routes.MapGet("/{accountId:guid}/subscriptions/{subscriptionReference}/items", ListItemsAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext context, Guid accountId, SubscriptionQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !BillingAccountEndpoints.TryGetCursor(context, SubscriptionQueryService.IsValidCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListAsync(accountId, token, cursor, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ListItemsAsync(HttpContext context, Guid accountId, string subscriptionReference,
        SubscriptionQueryService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !SubscriptionQueryService.IsValidCursor(subscriptionReference) ||
            !BillingAccountEndpoints.TryGetCursor(context, SubscriptionQueryService.IsValidItemCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListItemsAsync(accountId, token,
            subscriptionReference, cursor, cancellationToken)), context, loggerFactory, cancellationToken);
    }
}
