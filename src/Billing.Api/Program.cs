using Billing.Api.Features;
using Billing.Api.Features.BillingAccounts;
using Billing.Api.Features.Health;
using Billing.Api.Features.StripeWebhooks;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.AddDatabaseHealthCheck();
builder.Services.AddProblemDetails();
builder.Services.AddPooledDbContextFactory<BillingDbContext>((services, options) =>
    options.UseSqlServer(services.GetRequiredService<IConfiguration>().GetConnectionString("Billing")));
builder.AddDevelopmentStripeWebhookServices();
builder.AddDevelopmentBillingAccountServices();
builder.AddDevelopmentCheckoutServices();
builder.AddDevelopmentPaymentMethodPortalServices();
builder.AddDevelopmentCancellationPortalServices();

var app = builder.Build();
app.UseDevelopmentForwardedHeaders();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapDevelopmentDatabaseHealth();
app.MapDevelopmentStripeWebhook();
app.MapDevelopmentBillingAccounts();

app.Run();

/// <summary>Provides the API entry point for integration hosting.</summary>
public partial class Program
{
}
