using Billing.Application.Payments;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers opt-in development-only dispute snapshot queries.</summary>
internal static class DisputeEndpoints
{
    /// <summary>Maps the test-mode dispute query when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentDisputes(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Disputes:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        routes.MapGet("/{accountId:guid}/disputes", ListAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext context, Guid accountId, DisputeQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !BillingAccountEndpoints.TryGetCursor(context, DisputeQueryService.IsValidCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListAsync(accountId, token, cursor, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }
}
