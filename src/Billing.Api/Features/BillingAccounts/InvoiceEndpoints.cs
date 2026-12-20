using Billing.Application.Payments;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers opt-in development-only invoice queries.</summary>
internal static class InvoiceEndpoints
{
    /// <summary>Maps the test-mode invoice query when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentInvoices(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Invoices:Enabled"))
            return;
        CheckoutEndpoints.RequireTestStripeKey(app.Configuration);
        routes.MapGet("/{accountId:guid}/invoices", ListAsync);
        routes.MapGet("/{accountId:guid}/invoices/{invoiceReference}/payments", ListPaymentsAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext context, Guid accountId, InvoiceQueryService service,
        ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !BillingAccountEndpoints.TryGetCursor(context, InvoiceQueryService.IsValidCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () => Results.Ok(await service.ListAsync(accountId, token, cursor, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ListPaymentsAsync(HttpContext context, Guid accountId, string invoiceReference,
        InvoicePaymentQueryService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || !InvoiceQueryService.IsValidCursor(invoiceReference) ||
            !BillingAccountEndpoints.TryGetCursor(context, InvoicePaymentQueryService.IsValidCursor, out var cursor))
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
            Results.Ok(await service.ListAsync(accountId, token, invoiceReference, cursor, cancellationToken)), context, loggerFactory, cancellationToken);
    }
}
