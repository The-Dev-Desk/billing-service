using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Billing.Api.Features.Health;

/// <summary>Registers a separately enabled development database connectivity probe.</summary>
internal static class DatabaseHealthEndpoints
{
    private const string DatabaseTag = "database";

    /// <summary>Registers the bounded database connectivity check.</summary>
    /// <param name="builder">The API host builder.</param>
    internal static void AddDatabaseHealthCheck(this WebApplicationBuilder builder) =>
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: [DatabaseTag], timeout: TimeSpan.FromSeconds(4));

    /// <summary>Maps the probe only when explicitly enabled in Development.</summary>
    /// <param name="app">The API application.</param>
    internal static void MapDevelopmentDatabaseHealth(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Billing:DatabaseHealth:Enabled"))
            return;
        if (!app.Environment.IsDevelopment() || string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Billing")))
            throw new InvalidOperationException("Database health requires Development and a Billing database connection.");
        app.MapHealthChecks("/health/database", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(DatabaseTag)
        });
    }
}
