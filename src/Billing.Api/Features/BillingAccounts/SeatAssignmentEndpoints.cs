using Billing.Application.Payments;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers opt-in Development-only Checkout seat-assignment endpoints.</summary>
internal static class SeatAssignmentEndpoints
{
    /// <summary>Maps assignment endpoints when explicitly enabled.</summary>
    /// <param name="routes">The authenticated billing account route group.</param>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentSeatAssignments(this RouteGroupBuilder routes, WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:SeatAssignments:Enabled"))
            return;
        routes.MapGet("/{accountId:guid}/checkout/completions/{sessionReference}/assignments", ListAsync);
        routes.MapPost("/{accountId:guid}/checkout/completions/{sessionReference}/assignments/reconcile", ReconcileAsync);
        routes.MapPut("/{accountId:guid}/checkout/completions/{sessionReference}/assignments/{userId:guid}", AssignAsync);
        routes.MapDelete("/{accountId:guid}/checkout/completions/{sessionReference}/assignments/{userId:guid}", RemoveAsync);
    }

    private static async Task<IResult> AssignAsync(HttpContext context, Guid accountId, string sessionReference, Guid userId,
        Guid organizationId, string moduleCode, SeatAssignmentService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Valid(accountId, sessionReference, organizationId, moduleCode) || userId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.AssignAsync(accountId, sessionReference, organizationId, moduleCode, userId, token, cancellationToken);
            return result switch
            {
                SeatAssignmentResult.Assigned or SeatAssignmentResult.AlreadyAssigned => Results.NoContent(),
                SeatAssignmentResult.CapacityReached => Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    type: "urn:billing:errors:seat-capacity-reached", title: "Proposed seat capacity reached"),
                null or SeatAssignmentResult.Unavailable => Results.NotFound(),
                _ => throw new InvalidOperationException("Unknown seat assignment result.")
            };
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> RemoveAsync(HttpContext context, Guid accountId, string sessionReference, Guid userId,
        Guid organizationId, string moduleCode, SeatAssignmentService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Valid(accountId, sessionReference, organizationId, moduleCode) || userId == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
            await service.RemoveAsync(accountId, sessionReference, organizationId, moduleCode, userId, token, cancellationToken)
                ? Results.NoContent() : Results.NotFound(), context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ListAsync(HttpContext context, Guid accountId, string sessionReference, Guid organizationId,
        string moduleCode, Guid? after, SeatAssignmentService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Valid(accountId, sessionReference, organizationId, moduleCode) || after == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var page = await service.ListAsync(accountId, sessionReference, organizationId, moduleCode, after, token, cancellationToken);
            return page is null ? Results.NotFound() : Results.Ok(page);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ReconcileAsync(HttpContext context, Guid accountId, string sessionReference, Guid organizationId,
        string moduleCode, Guid? after, SeatAssignmentService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!Valid(accountId, sessionReference, organizationId, moduleCode) || after == Guid.Empty)
            return Results.BadRequest();
        var token = BillingAccountEndpoints.BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await BillingAccountEndpoints.ExecuteAsync(async () =>
        {
            var result = await service.ReconcileMembershipsAsync(accountId, sessionReference, organizationId, moduleCode, after, token, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }, context, loggerFactory, cancellationToken);
    }

    private static bool Valid(Guid accountId, string sessionReference, Guid organizationId, string moduleCode) =>
        accountId != Guid.Empty && organizationId != Guid.Empty && ProviderCursor.IsValid(sessionReference, "cs_test_") &&
        moduleCode is not null && CheckoutCatalog.IsValidModuleCursor(moduleCode);
}
