using System.Net.Http.Headers;
using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Application.Payments;
using Billing.Infrastructure.Identity;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Stripe;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Registers development-only payer association endpoints.</summary>
internal static class BillingAccountEndpoints
{
    /// <summary>Registers payer services without enabling their routes.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDevelopmentBillingAccountServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        builder.Services.AddAuthorization();
        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, configuration) =>
            {
                if (!configuration.GetValue<bool>("Billing:Accounts:Enabled"))
                    return;
                var authority = configuration["Billing:Identity:Authority"]!;
                var audience = configuration["Billing:Identity:Audience"]!;
                options.Authority = authority;
                options.Audience = audience;
                options.RequireHttpsMetadata = true;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = authority,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });
        builder.Services.AddSingleton<IOrganizationBillingAuthorizer>(services =>
            CreateIdentityAuthorizer(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton<IOrganizationMemberVerifier>(services =>
            CreateIdentityAuthorizer(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddScoped<IBillingAccountStore, BillingAccountStore>();
        builder.Services.AddScoped<BillingAccountService>();
        builder.Services.AddSingleton<RequireStrongAuthenticationFilter>();
    }

    private static IdentityOrganizationBillingAuthorizer CreateIdentityAuthorizer(IConfiguration configuration) =>
        new(new Uri(configuration["Billing:Identity:Origin"]!), configuration["Billing:Identity:TrustCaFile"]);

    /// <summary>Maps payer routes when their development-only configuration is explicitly enabled.</summary>
    /// <param name="app">The API application.</param>
    /// <exception cref="InvalidOperationException">The enabled configuration is unsafe or incomplete.</exception>
    internal static void MapDevelopmentBillingAccounts(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:Accounts:Enabled"))
        {
            if (app.Configuration.GetValue<bool>("Billing:CheckoutValidation:Enabled"))
                throw new InvalidOperationException("Checkout validation requires the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Checkout:Enabled"))
                throw new InvalidOperationException("Checkout requires the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:SeatAssignments:Enabled"))
                throw new InvalidOperationException("Seat assignments require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:ChangePreviews:Enabled"))
                throw new InvalidOperationException("Subscription change previews require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:ChangeQueries:Enabled"))
                throw new InvalidOperationException("Subscription change queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Portal:Enabled"))
                throw new InvalidOperationException("The payment-method portal requires the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Subscriptions:Enabled"))
                throw new InvalidOperationException("Subscription queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Invoices:Enabled"))
                throw new InvalidOperationException("Invoice queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:PaymentIntents:Enabled"))
                throw new InvalidOperationException("Payment intent queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Refunds:Enabled"))
                throw new InvalidOperationException("Refund queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Disputes:Enabled"))
                throw new InvalidOperationException("Dispute queries require the development billing account endpoints.");
            if (app.Configuration.GetValue<bool>("Billing:Cancellation:Enabled"))
                throw new InvalidOperationException("Cancellation requires the development billing account endpoints.");
            return;
        }
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException("Billing account endpoints are restricted to Development until the billing lifecycle is implemented.");

        var authority = app.Configuration["Billing:Identity:Authority"];
        var origin = app.Configuration["Billing:Identity:Origin"];
        var audience = app.Configuration["Billing:Identity:Audience"];
        if (!IsHttpsOrigin(authority) || !IsHttpsOrigin(origin) || string.IsNullOrWhiteSpace(audience) ||
            string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Billing")))
            throw new InvalidOperationException("Billing accounts require HTTPS Identity authority and origin, an audience, and a Billing database connection.");

        app.Services.GetRequiredService<IOrganizationBillingAuthorizer>();
        app.Services.GetRequiredService<IOrganizationMemberVerifier>();
        app.Services.GetRequiredService<RequireStrongAuthenticationFilter>();
        var routes = app.MapGroup("/v1/billing-accounts").RequireAuthorization()
            .AddEndpointFilter(async (context, next) =>
            {
                if (!context.HttpContext.Request.IsHttps)
                    return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "HTTPS required");
                return await next(context);
            })
            .AddEndpointFilter<RequireStrongAuthenticationFilter>().ExcludeFromDescription();
        routes.MapPost("", CreateAsync).WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapGet("/{accountId:guid}", GetAsync);
        routes.MapGet("/by-organization/{organizationId:guid}", GetByOrganizationAsync);
        routes.MapPost("/{accountId:guid}/organizations", LinkAsync).WithMetadata(new RequestSizeLimitAttribute(16384));
        routes.MapGet("/{accountId:guid}/organizations", ListOrganizationsAsync);
        routes.MapDevelopmentCheckout(app);
        routes.MapDevelopmentSeatAssignments(app);
        routes.MapDevelopmentPaymentMethodPortal(app);
        routes.MapDevelopmentSubscriptions(app);
        routes.MapDevelopmentInvoices(app);
        routes.MapDevelopmentPaymentIntents(app);
        routes.MapDevelopmentRefunds(app);
        routes.MapDevelopmentDisputes(app);
        routes.MapDevelopmentCancellationPortal(app);
    }

    private static async Task<IResult> CreateAsync(HttpContext context, OrganizationRequest request,
        BillingAccountService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (request.OrganizationId == Guid.Empty)
            return Results.BadRequest();
        var token = BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await ExecuteAsync(async () =>
        {
            var account = await service.GetOrCreateAsync(request.OrganizationId, token, cancellationToken);
            return Results.Ok(account);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> ListOrganizationsAsync(HttpContext context, Guid accountId, Guid? after,
        BillingAccountService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || after == Guid.Empty)
            return Results.BadRequest();
        var token = BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await ExecuteAsync(async () => Results.Ok(await service.ListOrganizationsAsync(accountId, after, token, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> GetByOrganizationAsync(HttpContext context, Guid organizationId,
        BillingAccountService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (organizationId == Guid.Empty)
            return Results.BadRequest();
        var token = BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await ExecuteAsync(async () =>
        {
            var account = await service.FindByOrganizationAsync(organizationId, token, cancellationToken);
            return account is null ? Results.NotFound() : Results.Ok(account);
        }, context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> GetAsync(HttpContext context, Guid accountId,
        BillingAccountService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty)
            return Results.BadRequest();
        var token = BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await ExecuteAsync(async () => Results.Ok(await service.GetAuthorizedAsync(accountId, token, cancellationToken)),
            context, loggerFactory, cancellationToken);
    }

    private static async Task<IResult> LinkAsync(HttpContext context, Guid accountId, OrganizationRequest request,
        BillingAccountService service, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (accountId == Guid.Empty || request.OrganizationId == Guid.Empty)
            return Results.BadRequest();
        var token = BearerToken(context);
        if (token is null)
            return Results.Unauthorized();
        return await ExecuteAsync(async () =>
        {
            await service.LinkAsync(accountId, request.OrganizationId, token, cancellationToken);
            return Results.NoContent();
        }, context, loggerFactory, cancellationToken);
    }

    /// <summary>Maps expected payer and checkout errors without disclosing sensitive details.</summary>
    /// <param name="operation">The authorized operation.</param>
    /// <param name="context">The current request context.</param>
    /// <param name="loggerFactory">The logging factory.</param>
    /// <param name="cancellationToken">The request cancellation token.</param>
    /// <returns>The operation result or an appropriate error.</returns>
    internal static async Task<IResult> ExecuteAsync(Func<Task<IResult>> operation, HttpContext context, ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation();
        }
        catch (BillingAccountAccessException)
        {
            return Results.NotFound();
        }
        catch (SubscriptionAccessException)
        {
            return Results.NotFound();
        }
        catch (InvoiceAccessException)
        {
            return Results.NotFound();
        }
        catch (BillingAccountConflictException)
        {
            return Results.Conflict();
        }
        catch (CustomerNotReadyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:customer-not-ready", title: "Payment customer is not ready");
        }
        catch (SubscriptionCancellationUnavailableException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:cancellation-unavailable", title: "Subscription cancellation unavailable");
        }
        catch (SubscriptionChangePreviewUnavailableException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:change-preview-unavailable", title: "Subscription change preview unavailable");
        }
        catch (CancellationPortalConfigurationException)
        {
            loggerFactory.CreateLogger("BillingAccounts").LogWarning("The Stripe cancellation portal configuration is unavailable or unsafe.");
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, type: "urn:billing:errors:cancellation-configuration", title: "Cancellation portal unavailable");
        }
        catch (ModuleNotAvailableException)
        {
            return Results.BadRequest();
        }
        catch (CheckoutPriceConfigurationException)
        {
            loggerFactory.CreateLogger("BillingAccounts").LogWarning("The configured Stripe prices are incompatible with Checkout.");
            context.Response.Headers.RetryAfter = "300";
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, type: "urn:billing:errors:checkout-prices-unavailable", title: "Checkout prices are unavailable");
        }
        catch (PaymentOperationException exception)
        {
            if (exception.Status == ExternalOperationClaimStatus.Busy)
            {
                context.Response.Headers.RetryAfter = "300";
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:operation-in-progress", title: "Payment operation in progress");
            }
            if (exception.Status == ExternalOperationClaimStatus.Conflict)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:operation-conflict", title: "Payment operation conflict");
            if (exception.Status == ExternalOperationClaimStatus.NeedsReconciliation)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, type: "urn:billing:errors:reconciliation-required", title: "Payment operation requires reconciliation");
            throw;
        }
        catch (StripeException)
        {
            loggerFactory.CreateLogger("BillingAccounts").LogWarning("The Stripe operation failed.");
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
        catch (HttpRequestException)
        {
            loggerFactory.CreateLogger("BillingAccounts").LogWarning("An upstream authorization or payment service is unavailable.");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            loggerFactory.CreateLogger("BillingAccounts").LogWarning("An upstream authorization or payment request timed out.");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>Retrieves a single bearer token from an authenticated request.</summary>
    /// <param name="context">The request context.</param>
    /// <returns>The bearer token, or null when the header is invalid.</returns>
    internal static string? BearerToken(HttpContext context)
    {
        var values = context.Request.Headers.Authorization;
        return values.Count == 1 && AuthenticationHeaderValue.TryParse(values[0], out var header) &&
            string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(header.Parameter)
            ? header.Parameter : null;
    }

    /// <summary>Reads one valid optional pagination cursor.</summary>
    /// <param name="context">The request context.</param>
    /// <param name="validator">The cursor validator.</param>
    /// <param name="cursor">The cursor, or null when absent.</param>
    /// <returns>Whether the query contains a valid cursor.</returns>
    internal static bool TryGetCursor(HttpContext context, Func<string?, bool> validator, out string? cursor)
    {
        var values = context.Request.Query["startingAfter"];
        cursor = values.Count == 1 ? values[0] : null;
        return values.Count == 0 || (values.Count == 1 && !string.IsNullOrEmpty(cursor) && validator(cursor));
    }

    private static bool IsHttpsOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment) && value!.EndsWith('/');
}
