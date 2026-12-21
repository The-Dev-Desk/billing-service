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
        using var handler = new RecordingHandler(Response(HttpStatusCode.OK, $"{{\"id\":\"{userId:D}\",\"status\":\"{status}\",\"version\":1}}"));
        using var authorizer = new IdentityOrganizationBillingAuthorizer(new Uri("https://identity.example.test/"), handler);

        Assert.Equal(expected, await authorizer.IsActiveMemberAsync(organizationId, userId, "test.access.token", CancellationToken.None));
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"/v1/users/{userId:D}", request.Path);
        Assert.Equal(organizationId.ToString("D"), request.Tenant);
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

        Assert.False(await authorizer.IsActiveMemberAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", CancellationToken.None));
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

        await Assert.ThrowsAsync<InvalidDataException>(() => authorizer.IsActiveMemberAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", CancellationToken.None));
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
            authorizer.IsActiveMemberAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", maximum.Token));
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

        var lookup = authorizer.IsActiveMemberAsync(Guid.NewGuid(), Guid.NewGuid(), "test.access.token", cancellation.Token);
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
        public List<(string? Path, string? Tenant, string? Authorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var tenant = request.Headers.TryGetValues("X-Tenant-Id", out var values) ? values.Single() : null;
            Requests.Add((request.RequestUri?.AbsolutePath, tenant, request.Headers.Authorization?.ToString()));
            return Task.FromResult(responses.Dequeue());
        }
    }
}
