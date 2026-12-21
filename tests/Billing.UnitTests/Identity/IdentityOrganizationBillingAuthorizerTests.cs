using System.Net;
using System.Text;
using Billing.Infrastructure.Identity;

namespace Billing.UnitTests.Identity;

/// <summary>Tests the Identity owner and tenant-access authorization boundary.</summary>
public sealed class IdentityOrganizationBillingAuthorizerTests
{
    /// <summary>Requires both Identity tenant access and current owner status.</summary>
    [Fact]
    public async Task IsOwner_UsesTenantGuardAndCurrentMembership()
    {
        var organizationId = Guid.NewGuid();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, "{}"),
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"role\":\"Owner\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var allowed = await authorizer.IsOwnerWithTenantAccessAsync(organizationId, "test.access.token", CancellationToken.None);

        Assert.True(allowed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal($"/v1/organizations/{organizationId:D}", handler.Requests[0].Path);
        Assert.Equal(organizationId.ToString("D"), handler.Requests[0].Tenant);
        Assert.Equal($"/v1/me/organizations/{organizationId:D}", handler.Requests[1].Path);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer test.access.token", request.Authorization));
    }

    /// <summary>Does not grant billing authority to other organization roles.</summary>
    /// <param name="role">The Identity role to check.</param>
    [Theory]
    [InlineData("Admin")]
    [InlineData("Member")]
    public async Task IsOwner_RejectsOtherRoles(string role)
    {
        var organizationId = Guid.NewGuid();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, "{}"),
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"role\":\"{role}\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.False(await authorizer.IsOwnerWithTenantAccessAsync(organizationId, "test.access.token", CancellationToken.None));
    }

    /// <summary>Stops without looking up ownership when Identity denies tenant access.</summary>
    /// <param name="status">The Identity denial status.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task IsOwner_StopsOnTenantDenial(HttpStatusCode status)
    {
        using var handler = new RecordingHandler(Response(status, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.False(await authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", CancellationToken.None));
        Assert.Single(handler.Requests);
    }

    /// <summary>Does not turn provider errors or redirects into a successful authorization.</summary>
    /// <param name="status">The unexpected Identity status.</param>
    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task IsOwner_PropagatesProviderFailure(HttpStatusCode status)
    {
        using var handler = new RecordingHandler(Response(status, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", CancellationToken.None));
        Assert.Equal(status, error.StatusCode);
        Assert.Single(handler.Requests);
    }

    /// <summary>Rejects mismatched organization data instead of accepting an unrelated response.</summary>
    [Fact]
    public async Task IsOwner_RejectsMismatchedOrganization()
    {
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, "{}"),
            Response(HttpStatusCode.OK, $"{{\"id\":\"{Guid.NewGuid():D}\",\"role\":\"Owner\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", CancellationToken.None));
    }

    /// <summary>Bounds a stalled Identity response body as part of the authorization operation.</summary>
    [Fact]
    public async Task IsOwner_TimesOutWhileReadingResponseBody()
    {
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, "{}"),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(1));
        using var maximum = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", maximum.Token));

        Assert.True(stream.ReadStarted.Task.IsCompleted);
        Assert.False(maximum.IsCancellationRequested);
    }

    /// <summary>Propagates caller cancellation while reading the Identity response body.</summary>
    [Fact]
    public async Task IsOwner_CancelsWhileReadingResponseBody()
    {
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, "{}"),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();

        var authorization = authorizer.IsOwnerWithTenantAccessAsync(Guid.NewGuid(), "test.access.token", cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => authorization);
    }

    /// <summary>Checks the active tenant user through the tenant-scoped Identity endpoint.</summary>
    /// <param name="status">The Identity user status.</param>
    /// <param name="expected">Whether membership is usable.</param>
    [Theory]
    [InlineData("active", true)]
    [InlineData("disabled", false)]
    public async Task IsActiveMember_UsesTenantScopedUser(string status, bool expected)
    {
        var organizationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\",\"status\":\"{status}\",\"version\":1}}"),
            Response(HttpStatusCode.OK, $"{{\"items\":[{{\"id\":\"{membershipId:D}\",\"userId\":\"{userId:D}\",\"role\":\"Member\",\"isActive\":true,\"version\":1}}],\"nextCursor\":null}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.Equal(expected ? membershipId : (Guid?)null,
            await authorizer.FindActiveMembershipIdAsync(organizationId, userId, "test.access.token", CancellationToken.None));
        var request = handler.Requests[0];
        Assert.Equal($"/v1/users/{userId:D}", request.Path);
        Assert.Equal(organizationId.ToString("D"), request.Tenant);
        Assert.Equal(expected ? 2 : 1, handler.Requests.Count);
        if (expected)
        {
            Assert.Equal("/v1/memberships", handler.Requests[1].Path);
            Assert.Equal($"?userId={userId:D}", handler.Requests[1].Query);
            Assert.Equal(organizationId.ToString("D"), handler.Requests[1].Tenant);
        }
    }

    /// <summary>Rejects malformed, incomplete, or conflicting targeted membership responses.</summary>
    /// <param name="variant">The invalid response variant.</param>
    [Theory]
    [InlineData("missing-items")]
    [InlineData("missing-cursor")]
    [InlineData("extra-page")]
    [InlineData("duplicate")]
    [InlineData("wrong-user")]
    [InlineData("missing-active")]
    [InlineData("changed-version")]
    public async Task IsActiveMember_RejectsInvalidMembershipPage(string variant)
    {
        var userId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var item = $"{{\"id\":\"{memberId:D}\",\"userId\":\"{(variant == "wrong-user" ? Guid.NewGuid() : userId):D}\",\"role\":\"Member\",\"version\":{(variant == "changed-version" ? 2 : 1)}" +
            (variant == "missing-active" ? "}" : ",\"isActive\":true}");
        var body = variant switch
        {
            "missing-items" => "{\"nextCursor\":null}",
            "missing-cursor" => $"{{\"items\":[{item}]}}",
            "extra-page" => $"{{\"items\":[{item}],\"nextCursor\":\"cursor\"}}",
            "duplicate" => $"{{\"items\":[{item},{item}],\"nextCursor\":null}}",
            _ => $"{{\"items\":[{item}],\"nextCursor\":null}}"
        };
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\",\"status\":\"active\",\"version\":1}}"),
            Response(HttpStatusCode.OK, body));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), userId, "test.access.token", CancellationToken.None));
    }

    /// <summary>Denies a membership that disappears or becomes inactive between the two Identity checks.</summary>
    /// <param name="inactive">Whether the response contains an inactive membership.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IsActiveMember_DeniesMissingOrInactiveMembership(bool inactive)
    {
        var userId = Guid.NewGuid();
        var item = inactive ? $"{{\"id\":\"{Guid.NewGuid():D}\",\"userId\":\"{userId:D}\",\"role\":\"Member\",\"isActive\":false,\"version\":1}}" : "";
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\",\"status\":\"active\",\"version\":1}}"),
            Response(HttpStatusCode.OK, $"{{\"items\":[{item}],\"nextCursor\":null}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.Null(await authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), userId, "test.access.token", CancellationToken.None));
    }

    /// <summary>Reads targeted membership IDs, retaining inactive memberships rather than treating them as removed.</summary>
    [Fact]
    public async Task FindExistingMemberships_UsesBoundedTenantQuery()
    {
        var organizationId = Guid.NewGuid();
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();
        var firstMembership = Guid.NewGuid();
        var secondMembership = Guid.NewGuid();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK,
            $"{{\"items\":[{{\"id\":\"{firstMembership:D}\",\"userId\":\"{firstUser:D}\",\"role\":\"Member\",\"isActive\":true,\"version\":1}}," +
            $"{{\"id\":\"{secondMembership:D}\",\"userId\":\"{secondUser:D}\",\"role\":\"Member\",\"isActive\":false,\"version\":2}}],\"nextCursor\":null}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var result = await authorizer.FindExistingMembershipIdsAsync(organizationId, [firstUser, secondUser], "test.access.token", CancellationToken.None);
        Assert.Equal(2, result.Count);
        Assert.Equal(firstMembership, result[firstUser]);
        Assert.Equal(secondMembership, result[secondUser]);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/v1/memberships", request.Path);
        Assert.Equal($"?userId={firstUser:D}&userId={secondUser:D}", request.Query);
        Assert.Equal(organizationId.ToString("D"), request.Tenant);
    }

    /// <summary>Accepts a complete empty page as evidence that the queried memberships are absent.</summary>
    [Fact]
    public async Task FindExistingMemberships_AcceptsEmptyPage()
    {
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, "{\"items\":[],\"nextCursor\":null}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var result = await authorizer.FindExistingMembershipIdsAsync(Guid.NewGuid(), [Guid.NewGuid()], "test.access.token", CancellationToken.None);
        Assert.Empty(result);
    }

    /// <summary>Propagates cancellation instead of interpreting an incomplete response as an empty page.</summary>
    [Fact]
    public async Task FindExistingMemberships_CancelsWhileReadingResponse()
    {
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();

        var lookup = authorizer.FindExistingMembershipIdsAsync(Guid.NewGuid(), [Guid.NewGuid()], "test.access.token", cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }

    /// <summary>Rejects empty, oversized, duplicate, or empty user IDs without sending a request.</summary>
    [Fact]
    public async Task FindExistingMemberships_RejectsInvalidBatches()
    {
        var user = Guid.NewGuid();
        using var handler = new RecordingHandler();
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);
        var organizationId = Guid.NewGuid();

        await Assert.ThrowsAsync<ArgumentException>(() => authorizer.FindExistingMembershipIdsAsync(organizationId, [], "test.access.token", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => authorizer.FindExistingMembershipIdsAsync(organizationId,
            Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray(), "test.access.token", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => authorizer.FindExistingMembershipIdsAsync(organizationId, [user, user], "test.access.token", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => authorizer.FindExistingMembershipIdsAsync(organizationId, [Guid.Empty], "test.access.token", CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    /// <summary>Never interprets authorization or service failures as an empty membership set.</summary>
    /// <param name="status">The Identity failure status.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FindExistingMemberships_PropagatesFailure(HttpStatusCode status)
    {
        using var handler = new RecordingHandler(Response(status, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            authorizer.FindExistingMembershipIdsAsync(Guid.NewGuid(), [Guid.NewGuid()], "test.access.token", CancellationToken.None));
        Assert.Equal(status, error.StatusCode);
    }

    /// <summary>Rejects unexpected, duplicate, or incomplete membership pages before cleanup.</summary>
    /// <param name="variant">The malformed page variant.</param>
    [Theory]
    [InlineData("unexpected")]
    [InlineData("duplicate")]
    [InlineData("duplicate-membership")]
    [InlineData("missing-cursor")]
    public async Task FindExistingMemberships_RejectsInvalidPage(string variant)
    {
        var user = Guid.NewGuid();
        var otherUser = Guid.NewGuid();
        var memberUser = variant == "unexpected" ? Guid.NewGuid() : user;
        var membershipId = Guid.NewGuid();
        var item = $"{{\"id\":\"{membershipId:D}\",\"userId\":\"{memberUser:D}\",\"role\":\"Member\",\"isActive\":true,\"version\":1}}";
        var body = variant switch
        {
            "duplicate" => $"{{\"items\":[{item},{item}],\"nextCursor\":null}}",
            "duplicate-membership" => $"{{\"items\":[{item},{{\"id\":\"{membershipId:D}\",\"userId\":\"{otherUser:D}\",\"role\":\"Member\",\"isActive\":true,\"version\":1}}],\"nextCursor\":null}}",
            "missing-cursor" => $"{{\"items\":[{item}]}}",
            _ => $"{{\"items\":[{item}],\"nextCursor\":null}}"
        };
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, body));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            authorizer.FindExistingMembershipIdsAsync(Guid.NewGuid(), [user, otherUser], "test.access.token", CancellationToken.None));
    }

    /// <summary>Denies missing or inaccessible tenant users.</summary>
    /// <param name="status">The Identity denial status.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task IsActiveMember_DeniesInaccessibleUser(HttpStatusCode status)
    {
        using var handler = new RecordingHandler(Response(status, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.Null(await authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", CancellationToken.None));
    }

    /// <summary>Rejects malformed or incomplete Identity user data.</summary>
    /// <param name="body">The invalid response body.</param>
    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("{\"status\":\"active\",\"version\":1}")]
    public async Task IsActiveMember_RejectsInvalidResponse(string body)
    {
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, body));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", CancellationToken.None));
    }

    /// <summary>Bounds a stalled Identity membership response body.</summary>
    [Fact]
    public async Task IsActiveMember_TimesOutWhileReadingResponseBody()
    {
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(1));
        using var maximum = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", maximum.Token));
        Assert.True(stream.ReadStarted.Task.IsCompleted);
        Assert.False(maximum.IsCancellationRequested);
    }

    /// <summary>Propagates caller cancellation while reading a membership response.</summary>
    [Fact]
    public async Task IsActiveMember_CancelsWhileReadingResponseBody()
    {
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();

        var lookup = authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }

    /// <summary>Bounds a stalled targeted membership response after the user lookup succeeds.</summary>
    [Fact]
    public async Task IsActiveMember_TimesOutWhileReadingMembership()
    {
        var userId = Guid.NewGuid();
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\",\"status\":\"active\",\"version\":1}}"),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(1));
        using var maximum = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            authorizer.FindActiveMembershipIdAsync(Guid.NewGuid(), userId, "test.access.token", maximum.Token));
        Assert.True(stream.ReadStarted.Task.IsCompleted);
        Assert.False(maximum.IsCancellationRequested);
    }

    /// <summary>Resolves the current caller and active organization membership through Identity.</summary>
    [Fact]
    public async Task FindCurrentMembership_UsesCallerEndpoints()
    {
        var organizationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{membershipId:D}\",\"membershipVersion\":7,\"role\":\"Member\"}}"),
            Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var result = await authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(userId, result.UserId);
        Assert.Equal(organizationId, result.OrganizationId);
        Assert.Equal(membershipId, result.MembershipId);
        Assert.Equal(7, result.MembershipVersion);
        Assert.Equal($"/v1/me/organizations/{organizationId:D}", handler.Requests[0].Path);
        Assert.Equal("/v1/me", handler.Requests[1].Path);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer " + "test.access.token", request.Authorization));
        Assert.All(handler.Requests, request => Assert.Null(request.Tenant));
    }

    /// <summary>Denies a revoked or inaccessible current membership or user.</summary>
    /// <param name="status">The Identity denial status.</param>
    /// <param name="denyUser">Whether the user lookup, rather than the membership lookup, is denied.</param>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    public async Task FindCurrentMembership_DeniesInaccessibleIdentity(HttpStatusCode status, bool denyUser)
    {
        var organizationId = Guid.NewGuid();
        using var handler = denyUser
            ? new RecordingHandler(Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{Guid.NewGuid():D}\",\"membershipVersion\":1,\"role\":\"Member\"}}"), Response(status, "{}"))
            : new RecordingHandler(Response(status, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.Null(await authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None));
        Assert.Equal(denyUser ? 2 : 1, handler.Requests.Count);
    }

    /// <summary>Rejects missing, mismatched, or invalid Identity membership fields.</summary>
    /// <param name="field">The invalid field to replace.</param>
    [Theory]
    [InlineData("id")]
    [InlineData("membershipId")]
    [InlineData("membershipVersion")]
    [InlineData("role")]
    public async Task FindCurrentMembership_RejectsInvalidMembership(string field)
    {
        var organizationId = Guid.NewGuid();
        var id = field == "id" ? Guid.NewGuid() : organizationId;
        var membershipId = field == "membershipId" ? Guid.Empty : Guid.NewGuid();
        var version = field == "membershipVersion" ? -1 : 1;
        var role = field == "role" ? "" : "Member";
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK,
            $"{{\"id\":\"{id:D}\",\"membershipId\":\"{membershipId:D}\",\"membershipVersion\":{version},\"role\":\"{role}\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None));
        Assert.Single(handler.Requests);
    }

    /// <summary>Propagates Identity outages rather than reporting an inaccessible membership.</summary>
    [Fact]
    public async Task FindCurrentMembership_PropagatesProviderFailure()
    {
        using var handler = new RecordingHandler(Response(HttpStatusCode.ServiceUnavailable, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => authorizer.FindAsync(Guid.NewGuid(), "test.access.token", CancellationToken.None));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
    }

    /// <summary>Rejects an omitted membership version instead of treating it as zero.</summary>
    [Fact]
    public async Task FindCurrentMembership_RejectsMissingVersion()
    {
        var organizationId = Guid.NewGuid();
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK,
            $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{Guid.NewGuid():D}\",\"role\":\"Member\"}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None));
    }

    /// <summary>Rejects incomplete or malformed current-user responses.</summary>
    /// <param name="body">The invalid Identity response.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("not-json")]
    public async Task FindCurrentMembership_RejectsInvalidUser(string body)
    {
        var organizationId = Guid.NewGuid();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{Guid.NewGuid():D}\",\"membershipVersion\":1,\"role\":\"Member\"}}"),
            Response(HttpStatusCode.OK, body));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None));
    }

    /// <summary>Propagates a user-lookup outage after a successful membership lookup.</summary>
    [Fact]
    public async Task FindCurrentMembership_PropagatesUserLookupFailure()
    {
        var organizationId = Guid.NewGuid();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{Guid.NewGuid():D}\",\"membershipVersion\":1,\"role\":\"Member\"}}"),
            Response(HttpStatusCode.TooManyRequests, "{}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => authorizer.FindAsync(organizationId, "test.access.token", CancellationToken.None));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
    }

    /// <summary>Propagates cancellation while reading the current user response.</summary>
    [Fact]
    public async Task FindCurrentMembership_CancelsWhileReadingUser()
    {
        var organizationId = Guid.NewGuid();
        using var stream = new BlockingStream();
        using var handler = new RecordingHandler(
            Response(HttpStatusCode.OK, $"{{\"id\":\"{organizationId:D}\",\"membershipId\":\"{Guid.NewGuid():D}\",\"membershipVersion\":1,\"role\":\"Member\"}}"),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler, TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();

        var lookup = authorizer.FindAsync(organizationId, "test.access.token", cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }

    /// <summary>Rejects unsafe Identity origins before sending any token.</summary>
    /// <param name="origin">The origin to reject.</param>
    [Theory]
    [InlineData("http://identity.example.test/")]
    [InlineData("https://identity.example.test/path")]
    [InlineData("https://user@identity.example.test/")]
    [InlineData("https://identity.example.test/?query=1")]
    public void Constructor_RejectsUnsafeOrigins(string origin)
    {
        Assert.Throws<ArgumentException>(() => new IdentityOrganizationBillingAuthorizer(new Uri(origin)));
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class BlockingStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class RecordingHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> responses = new(responses);
        public List<(string? Path, string? Tenant, string? Authorization, string? Query)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var tenant = request.Headers.TryGetValues("X-Tenant-Id", out var values) ? values.Single() : null;
            Requests.Add((request.RequestUri?.AbsolutePath, tenant, request.Headers.Authorization?.ToString(), request.RequestUri?.Query));
            return Task.FromResult(responses.Dequeue());
        }
    }
}
