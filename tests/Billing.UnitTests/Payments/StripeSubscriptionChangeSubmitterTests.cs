using System.Net;
using System.Text;
using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises the unexposed Stripe subscription change submission primitive.</summary>
public sealed class StripeSubscriptionChangeSubmitterTests
{
    private const string Response = "{\"id\":\"sub_test\",\"object\":\"subscription\",\"customer\":\"cus_test\",\"livemode\":false,\"pending_update\":null}";

    /// <summary>Preserves the canonical request while mapping the exact intended provider parameters.</summary>
    [Fact]
    public async Task Submit_UsesStableCanonicalRequestAndIdempotencyKey()
    {
        using var handler = new Handler(Response);
        var account = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var items = new List<SubscriptionChangeItem>
        {
            new(null, "price_new", 3, false),
            new("si_remove", null, null, true),
            new("si_old", null, 4, false)
        };
        var request = new StripeSubscriptionChangeSubmission(account, operation, "cus_test", "sub_test", items);
        var reversed = new StripeSubscriptionChangeSubmission(account, operation, "cus_test", "sub_test", items.AsEnumerable().Reverse());
        Assert.Equal(request.CanonicalData, reversed.CanonicalData);
        items.Clear();
        Assert.Equal(3, request.Items.Count);

        var observation = await Submitter(handler).SubmitAsync(request, CancellationToken.None);
        Assert.Equal(new SubscriptionChangeAcknowledgement(false, null, false, null), observation);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/v1/subscriptions/sub_test", handler.Path);
        Assert.Equal("2026-12-16.endive", handler.ApiVersion);
        Assert.Equal($"billing:subscription-change:{account:N}:{operation:N}", handler.IdempotencyKey);
        Assert.Equal(2, request.Version);
        Assert.Equal($"{account:N}:{operation:N}", request.OperationMarker);
        Assert.Contains($"metadata[billing_change_operation]={account:N}:{operation:N}", handler.Body);
        Assert.Contains("payment_behavior=pending_if_incomplete", handler.Body);
        Assert.Contains("proration_behavior=always_invoice", handler.Body);
        Assert.Contains("items[0][id]=si_old", handler.Body);
        Assert.Contains("items[0][quantity]=4", handler.Body);
        Assert.Contains("items[1][id]=si_remove", handler.Body);
        Assert.Contains("items[1][deleted]=true", handler.Body);
        Assert.Contains("items[2][price]=price_new", handler.Body);
        Assert.Contains("items[2][quantity]=3", handler.Body);
        Assert.DoesNotContain("customer=", handler.Body, StringComparison.Ordinal);
    }

    /// <summary>Binds every payer, operation, customer, subscription and item change to canonical data.</summary>
    [Fact]
    public void Submission_ChangesCanonicalDataWhenAnyBindingChanges()
    {
        var account = Guid.NewGuid();
        var operation = Guid.NewGuid();
        SubscriptionChangeItem[] items = [new("si_old", null, 4, false)];
        string Canonical(Guid payer, Guid id, string customer, string subscription, SubscriptionChangeItem[] changes) =>
            new StripeSubscriptionChangeSubmission(payer, id, customer, subscription, changes).CanonicalData;
        var original = Canonical(account, operation, "cus_test", "sub_test", items);
        Assert.NotEqual(original, Canonical(Guid.NewGuid(), operation, "cus_test", "sub_test", items));
        Assert.NotEqual(original, Canonical(account, Guid.NewGuid(), "cus_test", "sub_test", items));
        Assert.NotEqual(original, Canonical(account, operation, "cus_other", "sub_test", items));
        Assert.NotEqual(original, Canonical(account, operation, "cus_test", "sub_other", items));
        Assert.NotEqual(original, Canonical(account, operation, "cus_test", "sub_test", [new("si_old", null, 5, false)]));
    }

    /// <summary>Keeps the exact version-two canonical representation and generated metadata stable.</summary>
    [Fact]
    public void Submission_UsesVersionTwoCanonicalBytes()
    {
        var account = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var operation = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var request = new StripeSubscriptionChangeSubmission(account, operation, "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        const string expected = "{\"version\":2,\"accountId\":\"11111111-2222-3333-4444-555555555555\",\"operationId\":\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\",\"customerReference\":\"cus_test\",\"subscriptionReference\":\"sub_test\",\"paymentBehavior\":\"pending_if_incomplete\",\"prorationBehavior\":\"always_invoice\",\"operationMetadata\":{\"key\":\"billing_change_operation\",\"value\":\"11111111222233334444555555555555:aaaaaaaabbbbccccddddeeeeeeeeeeee\"},\"items\":[{\"ItemReference\":\"si_old\",\"PriceReference\":null,\"Quantity\":4,\"Deleted\":false}]}";
        Assert.Equal(expected, request.CanonicalData);
        Assert.Equal(expected, StripeSubscriptionChangeSubmission.Restore(expected).CanonicalData);
    }

    /// <summary>Restores the exact provider request for an idempotent retry without reading current subscription state.</summary>
    [Fact]
    public async Task Submission_RestoresExactProviderRequest()
    {
        var original = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false), new(null, "price_new", 3, false)]);
        var restored = StripeSubscriptionChangeSubmission.Restore(original.CanonicalData);
        Assert.Equal(original.CanonicalData, restored.CanonicalData);
        using var first = new Handler(Response);
        using var replay = new Handler(Response);
        await Submitter(first).SubmitAsync(original, CancellationToken.None);
        await Submitter(replay).SubmitAsync(restored, CancellationToken.None);
        Assert.Equal(first.Path, replay.Path);
        Assert.Equal(first.IdempotencyKey, replay.IdempotencyKey);
        Assert.Equal(first.Body, replay.Body);
    }

    /// <summary>Rejects formerly canonical version-one provider requests instead of replaying them.</summary>
    [Fact]
    public void Submission_RejectsVersionOneRequest()
    {
        var account = Guid.NewGuid();
        var operation = Guid.NewGuid();
        SubscriptionChangeItem[] items = [new("si_old", null, 4, false)];
        var data = JsonSerializer.Serialize(new
        {
            version = 1,
            accountId = account,
            operationId = operation,
            customerReference = "cus_test",
            subscriptionReference = "sub_test",
            paymentBehavior = "pending_if_incomplete",
            prorationBehavior = "always_invoice",
            items
        });
        Assert.Throws<InvalidDataException>(() => StripeSubscriptionChangeSubmission.Restore(data));
    }

    /// <summary>Rejects persisted requests that are unsupported, malformed, or not canonical.</summary>
    [Fact]
    public void Submission_RejectsInvalidPersistedRequests()
    {
        var original = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]).CanonicalData;
        var invalid = new[]
        {
            "{",
            original + " ",
            original.Replace("\"version\":2", "\"version\":1", StringComparison.Ordinal),
            original.Replace("\"version\":2", "\"version\":3", StringComparison.Ordinal),
            original.Replace("\"version\":2", "\"version\":2,\"version\":2", StringComparison.Ordinal),
            original.Replace("\"always_invoice\"", "\"none\"", StringComparison.Ordinal),
            original.Replace("\"billing_change_operation\"", "\"other_key\"", StringComparison.Ordinal),
            original.Replace("\"value\":\"", "\"value\":\"tampered", StringComparison.Ordinal),
            original.Replace("\"cus_test\"", "null", StringComparison.Ordinal),
            original.Replace("\"Quantity\":4", "\"Quantity\":null", StringComparison.Ordinal),
            original.Replace("\"Deleted\":false", "\"Deleted\":\"false\"", StringComparison.Ordinal),
            original.Replace("\"accountId\":\"", "\"accountId\":0,\"extra\":\"", StringComparison.Ordinal),
            original.Insert(original.Length - 1, ",\"extra\":1")
        };
        foreach (var data in invalid)
            Assert.Throws<InvalidDataException>(() => StripeSubscriptionChangeSubmission.Restore(data));
    }

    /// <summary>Rejects ambiguous, duplicate and unbounded provider modifications.</summary>
    [Fact]
    public void Submission_RejectsInvalidItems()
    {
        void Invalid(IEnumerable<SubscriptionChangeItem> items) => Assert.Throws<ArgumentException>(() =>
            new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test", items));
        Invalid([]);
        Invalid([new("si_one", "price_one", 1, false)]);
        Invalid([new("si_one", null, 1, true)]);
        Invalid([new(null, "price_one", 0, false)]);
        Invalid([new("si_one", null, 1, false), new("si_one", null, null, true)]);
        Invalid([new(null, "price_one", 1, false), new(null, "price_one", 2, false)]);
        Invalid(Enumerable.Range(0, 21).Select(index => new SubscriptionChangeItem($"si_{index}", null, 1, false)));
    }

    /// <summary>Never allows a live or malformed key to create a mutating submitter.</summary>
    /// <param name="key">The disallowed key.</param>
    [Theory]
    [InlineData("sk_live_not_a_real_key")]
    [InlineData("rk_live_not_a_real_key")]
    [InlineData("sk_test_")]
    public void Submitter_RejectsUnsafeKeys(string key)
    {
        using var handler = new Handler(Response);
        Assert.Throws<InvalidOperationException>(() => Submitter(handler, key));
        Assert.Null(handler.Path);
    }

    /// <summary>Rejects malformed, live or mismatched responses without treating them as proof of failure.</summary>
    /// <param name="original">The valid response fragment.</param>
    /// <param name="replacement">The invalid response fragment.</param>
    [Theory]
    [InlineData("\"id\":\"sub_test\"", "\"id\":\"sub_other\"")]
    [InlineData("\"customer\":\"cus_test\"", "\"customer\":\"cus_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData(",\"livemode\":false", "")]
    public async Task Submit_RejectsUnverifiableResponses(string original, string replacement)
    {
        using var handler = new Handler(Response.Replace(original, replacement, StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submitter(handler).SubmitAsync(request, CancellationToken.None));
        Assert.Equal("/v1/subscriptions/sub_test", handler.Path);
    }

    /// <summary>Reports only the marker contained in explicitly supplied pending-update metadata.</summary>
    /// <param name="caseName">The metadata shape to return.</param>
    /// <param name="expected">The expected non-authoritative observation.</param>
    [Theory]
    [InlineData("match", true)]
    [InlineData("different", false)]
    [InlineData("empty", false)]
    [InlineData("null", null)]
    [InlineData("omitted", null)]
    public async Task Submit_ObservesPendingMarkerWithoutResolvingChange(string caseName, bool? expected)
    {
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var metadata = caseName switch
        {
            "match" => $",\"metadata\":{{\"billing_change_operation\":\"{request.OperationMarker}\"}}",
            "different" => ",\"metadata\":{\"billing_change_operation\":\"another-operation\"}",
            "empty" => ",\"metadata\":{}",
            "null" => ",\"metadata\":null",
            _ => string.Empty
        };
        using var handler = new Handler(Response.Replace("\"pending_update\":null", $"\"pending_update\":{{\"expires_at\":1900000000{metadata}}}", StringComparison.Ordinal));
        var observation = await Submitter(handler).SubmitAsync(request, CancellationToken.None);
        Assert.True(observation.HasPendingUpdate);
        Assert.Equal(expected, observation.PendingMarkerMatches);
        Assert.False(observation.LatestInvoiceReported);
    }

    /// <summary>Rejects ambiguous marker fields rather than producing a misleading observation.</summary>
    [Fact]
    public async Task Submit_RejectsDuplicatePendingMarkers()
    {
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var metadata = $"\"metadata\":{{\"billing_change_operation\":\"{request.OperationMarker}\",\"billing_change_operation\":\"other\"}}";
        using var handler = new Handler(Response.Replace("\"pending_update\":null", $"\"pending_update\":{{\"expires_at\":1900000000,{metadata}}}", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submitter(handler).SubmitAsync(request, CancellationToken.None));
    }

    /// <summary>Does not turn an omitted pending-update field into a negative observation.</summary>
    [Fact]
    public async Task Submit_ReportsUnknownPendingUpdateWhenOmitted()
    {
        using var handler = new Handler(Response.Replace(",\"pending_update\":null", "", StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var observation = await Submitter(handler).SubmitAsync(request, CancellationToken.None);
        Assert.Null(observation.HasPendingUpdate);
        Assert.Null(observation.PendingUpdateExpiresAt);
    }

    /// <summary>Leaves the outcome uncertain when a reported pending update has no valid expiration.</summary>
    [Fact]
    public async Task Submit_RejectsIncompletePendingUpdate()
    {
        using var handler = new Handler(Response.Replace("\"pending_update\":null", "\"pending_update\":{}", StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submitter(handler).SubmitAsync(request, CancellationToken.None));
    }

    /// <summary>Accepts a validated acknowledgement regardless of whether Stripe reports a pending update.</summary>
    [Theory]
    [InlineData("\"pending_update\":null", false)]
    [InlineData("\"pending_update\":{\"expires_at\":1900000000}", true)]
    public async Task Submit_AcknowledgementDoesNotClassifyOutcome(string pending, bool expectedPending)
    {
        using var handler = new Handler(Response.Replace("\"pending_update\":null", pending, StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var observation = await Submitter(handler).SubmitAsync(request, CancellationToken.None);
        Assert.Equal(expectedPending, observation.HasPendingUpdate);
        Assert.Equal(expectedPending ? DateTimeOffset.FromUnixTimeSeconds(1900000000) : null, observation.PendingUpdateExpiresAt);
        Assert.Equal("/v1/subscriptions/sub_test", handler.Path);
    }

    /// <summary>Distinguishes an omitted latest invoice from an explicit null or valid reference.</summary>
    /// <param name="field">The provider response field to append.</param>
    /// <param name="reported">Whether the field was supplied.</param>
    /// <param name="reference">The observed invoice identifier, if any.</param>
    [Theory]
    [InlineData("", false, null)]
    [InlineData(",\"latest_invoice\":null", true, null)]
    [InlineData(",\"latest_invoice\":\"in_latest\"", true, "in_latest")]
    [InlineData(",\"latest_invoice\":{\"id\":\"in_latest\",\"object\":\"invoice\"}", true, "in_latest")]
    public async Task Submit_ReportsLatestInvoiceWithoutAttributingItToChange(string field, bool reported, string? reference)
    {
        using var handler = new Handler(Response.Replace(",\"pending_update\":null", $",\"pending_update\":null{field}", StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var observation = await Submitter(handler).SubmitAsync(request, CancellationToken.None);
        Assert.Equal(reported, observation.LatestInvoiceReported);
        Assert.Equal(reference, observation.LatestInvoiceReference);
    }

    /// <summary>Fails closed on a malformed latest invoice reference after submission.</summary>
    [Fact]
    public async Task Submit_RejectsInvalidInvoiceObservation()
    {
        using var handler = new Handler(Response.Replace(",\"pending_update\":null", ",\"pending_update\":null,\"latest_invoice\":\"invalid\"", StringComparison.Ordinal));
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submitter(handler).SubmitAsync(request, CancellationToken.None));
    }

    /// <summary>Propagates caller cancellation after a submission starts, leaving the outcome uncertain.</summary>
    [Fact]
    public async Task Submit_PropagatesCancellation()
    {
        using var handler = new BlockingHandler();
        using var cancellation = new CancellationTokenSource();
        var request = new StripeSubscriptionChangeSubmission(Guid.NewGuid(), Guid.NewGuid(), "cus_test", "sub_test",
            [new("si_old", null, 4, false)]);
        var submission = Submitter(handler).SubmitAsync(request, cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => submission);
    }

    private static StripeSubscriptionChangeSubmitter Submitter(HttpMessageHandler handler, string key = "sk_test_not_a_real_key") => new(
        new StripeClient(key, httpClient: new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0)));

    private sealed class Handler(string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? IdempotencyKey { get; private set; }
        public string? ApiVersion { get; private set; }
        public string Body { get; private set; } = string.Empty;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
            ApiVersion = request.Headers.TryGetValues("Stripe-Version", out var versions) ? versions.Single() : null;
            Body = Uri.UnescapeDataString(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The request unexpectedly completed.");
        }
    }
}
