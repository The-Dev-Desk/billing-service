using System.Globalization;
using System.Security.Claims;

namespace Billing.Api.Features.BillingAccounts;

/// <summary>Requires recent provider-issued MFA evidence for billing account operations.</summary>
internal sealed class RequireStrongAuthenticationFilter : IEndpointFilter
{
    private readonly string issuer;
    private readonly string timestampClaim;
    private readonly string factorClaim;
    private readonly HashSet<string> allowedClients;

    /// <summary>Creates the filter from the configured Identity claim namespace and allowed clients.</summary>
    /// <param name="configuration">The API configuration.</param>
    /// <exception cref="InvalidOperationException">The MFA configuration is unsafe or incomplete.</exception>
    public RequireStrongAuthenticationFilter(IConfiguration configuration)
    {
        issuer = configuration["Billing:Identity:Authority"] ?? throw new InvalidOperationException("Identity authority is required.");
        var claimNamespace = configuration["Billing:Identity:MfaClaimNamespace"];
        if (!Uri.TryCreate(claimNamespace, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !claimNamespace.EndsWith('/') || claimNamespace.Length > 400)
            throw new InvalidOperationException("A valid HTTPS MFA claim namespace ending in a slash is required.");
        allowedClients = configuration.GetSection("Billing:Identity:AllowedClients").GetChildren()
            .Select(child => child.Value ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        if (allowedClients.Count == 0 || allowedClients.Any(client => string.IsNullOrWhiteSpace(client) || client.Length > 256))
            throw new InvalidOperationException("At least one valid administrative client ID is required.");
        timestampClaim = claimNamespace + "mfa_at";
        factorClaim = claimNamespace + "mfa_factor";
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!HasRecentStrongAuthentication(context.HttpContext.User))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, type: "urn:billing:errors:mfa-required",
                title: "Multi-factor authentication required");
        return await next(context);
    }

    private bool HasRecentStrongAuthentication(ClaimsPrincipal principal)
    {
        var identities = principal.Identities.ToArray();
        if (identities.Length != 1 || !identities[0].IsAuthenticated || principal.HasClaim(claim => claim.Type == "act"))
            return false;
        var subject = Single(principal, "sub");
        var client = Single(principal, "azp");
        if (string.IsNullOrWhiteSpace(subject) || subject.EndsWith("@clients", StringComparison.Ordinal) ||
            !string.Equals(Single(principal, "iss"), issuer, StringComparison.Ordinal) || client is null || !allowedClients.Contains(client))
            return false;
        var factor = Single(principal, factorClaim);
        if (factor is not ("otp" or "webauthn-platform" or "webauthn-roaming") ||
            !DateTimeOffset.TryParseExact(Single(principal, timestampClaim), "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var authenticatedAt))
            return false;
        var age = DateTimeOffset.UtcNow - authenticatedAt;
        return age >= TimeSpan.Zero && age <= TimeSpan.FromMinutes(5);
    }

    private static string? Single(ClaimsPrincipal principal, string type)
    {
        var values = principal.FindAll(type).Take(2).ToArray();
        return values.Length == 1 ? values[0].Value : null;
    }
}
