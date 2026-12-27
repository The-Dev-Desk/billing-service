using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Billing.Application.Authorization;

namespace Billing.Infrastructure.Identity;

/// <summary>Consults Identity for current organization ownership and tenant access.</summary>
/// <remarks>Identity must enforce its tenant MFA policy. This does not authorize a shared billing account.</remarks>
public sealed class IdentityOrganizationBillingAuthorizer : IOrganizationBillingAuthorizer, IOrganizationMemberVerifier,
    ICurrentOrganizationMembershipReader, IDisposable
{
    private const int MaximumResponseBytes = 16384;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client;
    private readonly TimeSpan requestTimeout;
    private readonly X509Certificate2? trustCertificate;

    /// <summary>Creates an authorizer for a trusted HTTPS Identity origin.</summary>
    /// <param name="identityOrigin">The configured Identity API origin, without a path.</param>
    /// <exception cref="ArgumentException">The configured origin is invalid.</exception>
    public IdentityOrganizationBillingAuthorizer(Uri identityOrigin)
        : this(identityOrigin, (string?)null)
    {
    }

    /// <summary>Creates an authorizer with optional private Identity CA trust.</summary>
    /// <param name="identityOrigin">The configured Identity API origin, without a path.</param>
    /// <param name="trustCaFile">An optional PEM file containing the private Identity CA.</param>
    /// <exception cref="ArgumentException">The configured origin or CA certificate is invalid.</exception>
    public IdentityOrganizationBillingAuthorizer(Uri identityOrigin, string? trustCaFile)
        : this(identityOrigin, CreateHandler(identityOrigin, trustCaFile))
    {
    }

    private IdentityOrganizationBillingAuthorizer(Uri identityOrigin, HandlerConfiguration configuration)
        : this(identityOrigin, configuration.Handler)
    {
        trustCertificate = configuration.Certificate;
    }

    /// <summary>Creates an authorizer with an explicit request handler for isolated tests.</summary>
    /// <param name="identityOrigin">The configured Identity API origin.</param>
    /// <param name="handler">The owned HTTP handler, which must not follow redirects.</param>
    /// <param name="requestTimeout">An optional overall timeout for isolated tests.</param>
    internal IdentityOrganizationBillingAuthorizer(Uri identityOrigin, HttpMessageHandler handler, TimeSpan? requestTimeout = null)
    {
        ValidateOrigin(identityOrigin);
        ArgumentNullException.ThrowIfNull(handler);
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(15);
        if (this.requestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        client = new HttpClient(handler) { BaseAddress = identityOrigin, Timeout = Timeout.InfiniteTimeSpan };
    }

    private static HandlerConfiguration CreateHandler(Uri identityOrigin, string? trustCaFile)
    {
        ValidateOrigin(identityOrigin);
        if (trustCaFile is null)
            return new HandlerConfiguration(new SocketsHttpHandler { AllowAutoRedirect = false }, null);
        if (string.IsNullOrWhiteSpace(trustCaFile))
            throw new ArgumentException("Identity CA file must not be empty.", nameof(trustCaFile));

        var pem = File.ReadAllText(trustCaFile);
        if (!PemEncoding.TryFind(pem, out var fields) || pem[fields.Label] != "CERTIFICATE" ||
            !string.IsNullOrWhiteSpace(pem[..fields.Location.Start]) || !string.IsNullOrWhiteSpace(pem[fields.Location.End..]))
            throw new ArgumentException("Identity CA file must contain one PEM certificate.", nameof(trustCaFile));
        var certificate = X509Certificate2.CreateFromPem(pem);
        var owned = false;
        try
        {
            var constraints = certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault();
            if (constraints is null || !constraints.CertificateAuthority)
                throw new ArgumentException("Identity trust certificate must be a CA.", nameof(trustCaFile));
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck
            };
            policy.CustomTrustStore.Add(certificate);
            policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
            handler.SslOptions.CertificateChainPolicy = policy;
            owned = true;
            return new HandlerConfiguration(handler, certificate);
        }
        finally
        {
            if (!owned)
                certificate.Dispose();
        }
    }

    private static void ValidateOrigin(Uri identityOrigin)
    {
        if (identityOrigin is null || !identityOrigin.IsAbsoluteUri || identityOrigin.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(identityOrigin.UserInfo) || identityOrigin.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(identityOrigin.Query) || !string.IsNullOrEmpty(identityOrigin.Fragment))
            throw new ArgumentException("Identity must use an HTTPS origin without a path, credentials, query, or fragment.", nameof(identityOrigin));
    }

    /// <inheritdoc />
    public async Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("An organization identifier is required.", nameof(organizationId));
        ValidateToken(accessToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        cancellationToken = timeout.Token;
        using var tenantRequest = Request($"v1/organizations/{organizationId:D}", accessToken);
        tenantRequest.Headers.Add("X-Tenant-Id", organizationId.ToString("D"));
        using var tenantResponse = await client.SendAsync(tenantRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!RequireSuccessOrDeny(tenantResponse))
            return false;

        using var ownerRequest = Request($"v1/me/organizations/{organizationId:D}", accessToken);
        using var ownerResponse = await client.SendAsync(ownerRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!RequireSuccessOrDeny(ownerResponse))
            return false;

        var organization = await ReadAsync<CurrentOrganization>(ownerResponse, cancellationToken);
        if (organization.Id != organizationId || string.IsNullOrWhiteSpace(organization.Role))
            throw new InvalidDataException("Identity returned an invalid organization response.");
        return string.Equals(organization.Role, "Owner", StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public async Task<Guid?> FindActiveMembershipIdAsync(Guid organizationId, Guid userId, string accessToken, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty || userId == Guid.Empty)
            throw new ArgumentException("Organization and user identifiers are required.");
        ValidateToken(accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        using var request = Request($"v1/users/{userId:D}", accessToken);
        request.Headers.Add("X-Tenant-Id", organizationId.ToString("D"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!RequireSuccessOrDeny(response))
            return null;
        var user = await ReadAsync<TenantUser>(response, timeout.Token);
        if (user.Id != userId || user.Status is not ("active" or "disabled") || user.Version is null or < 0)
            throw new InvalidDataException("Identity returned an invalid tenant user response.");
        if (user.Status != "active")
            return null;

        var memberships = await ReadMembershipsAsync(organizationId, [userId], accessToken, true, timeout.Token);
        if (memberships is null || memberships.Length == 0)
            return null;
        var membership = memberships[0];
        if (membership.IsActive != true)
            return null;
        if (membership.Version != user.Version)
            throw new InvalidDataException("Identity membership changed during verification.");
        return membership.Id;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, Guid>> FindExistingMembershipIdsAsync(Guid organizationId, IReadOnlyList<Guid> userIds,
        string accessToken, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("An organization identifier is required.", nameof(organizationId));
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count is 0 or > 20 || userIds.Any(id => id == Guid.Empty) || userIds.Distinct().Count() != userIds.Count)
            throw new ArgumentException("One to twenty distinct user identifiers are required.", nameof(userIds));
        ValidateToken(accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        var memberships = await ReadMembershipsAsync(organizationId, userIds, accessToken, false, timeout.Token)
            ?? throw new InvalidOperationException("Identity returned an unavailable membership page.");
        return memberships.ToDictionary(item => item.UserId, item => item.Id);
    }

    private async Task<TenantMembership[]?> ReadMembershipsAsync(Guid organizationId, IReadOnlyList<Guid> userIds, string accessToken,
        bool allowDenial, CancellationToken cancellationToken)
    {
        var query = string.Join("&", userIds.Select(id => $"userId={id:D}"));
        using var request = Request($"v1/memberships?{query}", accessToken);
        request.Headers.Add("X-Tenant-Id", organizationId.ToString("D"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            if (allowDenial && !RequireSuccessOrDeny(response))
                return null;
            throw new HttpRequestException("Identity could not read organization memberships.", null, response.StatusCode);
        }
        var page = await ReadAsync<TenantMembershipPage>(response, cancellationToken);
        if (page.Items is null || page.Items.Length > userIds.Count || page.NextCursor.ValueKind != JsonValueKind.Null ||
            page.Items.Any(item => item is null || item.Id == Guid.Empty || !userIds.Contains(item.UserId) || item.IsActive is null ||
                item.Version is null or < 0 || string.IsNullOrWhiteSpace(item.Role)) ||
            page.Items.Select(item => item!.UserId).Distinct().Count() != page.Items.Length ||
            page.Items.Select(item => item!.Id).Distinct().Count() != page.Items.Length)
            throw new InvalidDataException("Identity returned an invalid membership page.");
        return page.Items.Select(item => item!).ToArray();
    }

    /// <inheritdoc />
    public async Task<CurrentOrganizationMembership?> FindAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("An organization identifier is required.", nameof(organizationId));
        ValidateToken(accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(requestTimeout);
        using var organizationRequest = Request($"v1/me/organizations/{organizationId:D}", accessToken);
        using var organizationResponse = await client.SendAsync(organizationRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!RequireSuccessOrDeny(organizationResponse))
            return null;
        var organization = await ReadAsync<CurrentMembershipOrganization>(organizationResponse, timeout.Token);
        if (organization.Id != organizationId || organization.MembershipId == Guid.Empty || organization.MembershipVersion is null or < 0 ||
            string.IsNullOrWhiteSpace(organization.Role))
            throw new InvalidDataException("Identity returned an invalid current membership response.");

        using var userRequest = Request("v1/me", accessToken);
        using var userResponse = await client.SendAsync(userRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!RequireSuccessOrDeny(userResponse))
            return null;
        var user = await ReadAsync<CurrentUser>(userResponse, timeout.Token);
        if (user.Id == Guid.Empty)
            throw new InvalidDataException("Identity returned an invalid current user response.");
        return new CurrentOrganizationMembership(user.Id, organizationId, organization.MembershipId, organization.MembershipVersion.Value);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        if (response.Content.Headers.ContentLength > MaximumResponseBytes)
            throw new InvalidDataException("Identity returned an oversized response.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaximumResponseBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
                break;
            length += read;
        }
        if (length > MaximumResponseBytes)
            throw new InvalidDataException("Identity returned an oversized response.");
        try
        {
            return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), JsonOptions)
                ?? throw new InvalidDataException("Identity returned an invalid response.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Identity returned an invalid response.");
        }
    }

    /// <summary>Disposes the owned HTTP client and handler.</summary>
    public void Dispose()
    {
        client.Dispose();
        trustCertificate?.Dispose();
    }

    private sealed record HandlerConfiguration(SocketsHttpHandler Handler, X509Certificate2? Certificate);

    private static void ValidateToken(string accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken) || accessToken.Length > 16384 || accessToken.Any(char.IsWhiteSpace) || accessToken.Any(char.IsControl))
            throw new ArgumentException("A valid bearer token is required.", nameof(accessToken));
    }

    private static HttpRequestMessage Request(string path, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static bool RequireSuccessOrDeny(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.OK)
            return true;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            return false;
        throw new HttpRequestException("Identity could not authorize the organization.", null, response.StatusCode);
    }

    private sealed record CurrentOrganization(Guid Id, string? Role);
    private sealed record CurrentMembershipOrganization(Guid Id, Guid MembershipId, string? Role, long? MembershipVersion);
    private sealed record CurrentUser(Guid Id);
    private sealed record TenantUser(Guid Id, string? Status, long? Version);
    private sealed record TenantMembershipPage(TenantMembership?[]? Items, JsonElement NextCursor);
    private sealed record TenantMembership(Guid Id, Guid UserId, string? Role, bool? IsActive, long? Version);
}
