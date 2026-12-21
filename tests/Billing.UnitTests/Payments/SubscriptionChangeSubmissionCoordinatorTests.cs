using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Billing.Infrastructure.Payments;

namespace Billing.UnitTests.Payments;

/// <summary>Exercises the unexposed fenced submission coordinator.</summary>
public sealed class SubscriptionChangeSubmissionCoordinatorTests
{
    /// <summary>Journals the complete canonical request before submission and records only a provider observation.</summary>
    [Fact]
    public async Task Submit_ClaimsBeforeSendingAndRecordsFencedObservation()
    {
        var request = Request();
        var journal = new TestJournal();
        var submitter = new TestSubmitter { Journal = journal };
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new TestCompletions(request), journal, submitter);

        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, await coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Equal(request.CanonicalData, journal.RequestData);
        Assert.Equal(request.Provider.CanonicalData, submitter.Sent!.CanonicalData);
        Assert.Equal(journal.Claim.LeaseId, journal.RecordedLease);
        Assert.Equal(submitter.Observation, journal.RecordedObservation);
    }

    /// <summary>Does not submit while another operation owns the fence or requires reconciliation.</summary>
    /// <param name="status">The non-acquired journal state.</param>
    [Theory]
    [InlineData(SubscriptionChangeClaimStatus.Busy)]
    [InlineData(SubscriptionChangeClaimStatus.Conflict)]
    [InlineData(SubscriptionChangeClaimStatus.Submitted)]
    [InlineData(SubscriptionChangeClaimStatus.NeedsReconciliation)]
    public async Task Submit_DoesNotSendWithoutLease(SubscriptionChangeClaimStatus status)
    {
        var request = Request();
        var journal = new TestJournal { Claim = new SubscriptionChangeClaim(status) };
        var submitter = new TestSubmitter();
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new TestCompletions(request), journal, submitter);

        Assert.Equal(status, await coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Null(submitter.Sent);
        Assert.Null(journal.RecordedLease);
    }

    /// <summary>Rejects missing or inconsistent associations before claiming or calling the provider.</summary>
    /// <param name="missing">Whether the recorded completion is missing.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_RejectsConflictingCheckout(bool missing)
    {
        var request = Request();
        var completions = new TestCompletions(request) { Missing = missing, WrongSubscription = !missing };
        var journal = new TestJournal();
        var submitter = new TestSubmitter();
        var coordinator = new SubscriptionChangeSubmissionCoordinator(completions, journal, submitter);

        await Assert.ThrowsAsync<InvalidDataException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Null(journal.RequestData);
        Assert.Null(submitter.Sent);
    }

    /// <summary>Leaves the journal unresolved when the provider fails or the caller cancels.</summary>
    /// <param name="cancel">Whether to simulate cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submit_PropagatesUncertainProviderOutcomes(bool cancel)
    {
        var request = Request();
        var journal = new TestJournal();
        var submitter = new TestSubmitter { Failure = cancel ? new OperationCanceledException() : new HttpRequestException() };
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new TestCompletions(request), journal, submitter);

        if (cancel)
            await Assert.ThrowsAsync<OperationCanceledException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.NotNull(journal.RequestData);
        Assert.Null(journal.RecordedLease);
    }

    /// <summary>Never reports a response as recorded when the submission lease has been lost.</summary>
    [Fact]
    public async Task Submit_ThrowsWhenFencingRejectsResponse()
    {
        var request = Request();
        var journal = new TestJournal { AcceptResponse = false };
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new TestCompletions(request), journal, new TestSubmitter());

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Equal(journal.Claim.LeaseId, journal.RecordedLease);
    }

    /// <summary>Rejects malformed claim and lease combinations before submission.</summary>
    /// <param name="status">The returned claim status.</param>
    /// <param name="hasLease">Whether the claim includes a lease.</param>
    [Theory]
    [InlineData(SubscriptionChangeClaimStatus.Acquired, false)]
    [InlineData(SubscriptionChangeClaimStatus.Busy, true)]
    [InlineData((SubscriptionChangeClaimStatus)99, false)]
    public async Task Submit_RejectsInvalidClaims(SubscriptionChangeClaimStatus status, bool hasLease)
    {
        var request = Request();
        var journal = new TestJournal { Claim = new SubscriptionChangeClaim(status, hasLease ? Guid.NewGuid() : null) };
        var submitter = new TestSubmitter();
        var coordinator = new SubscriptionChangeSubmissionCoordinator(new TestCompletions(request), journal, submitter);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.SubmitAsync(request, CancellationToken.None));
        Assert.Null(submitter.Sent);
    }

    private static SubscriptionChangeJournalRequest Request()
    {
        var account = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var provider = new StripeSubscriptionChangeSubmission(account, Guid.NewGuid(), "cus_test", "sub_test",
            [new SubscriptionChangeItem("si_test", null, 2, false)]);
        var page = new SubscriptionItemPage([new SubscriptionItemView("si_test", "price_test", 1, null, null)], null, false);
        var catalog = new CheckoutCatalog([new("reports", "price_test")], new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        return SubscriptionChangeJournalRequest.Create("cs_test_1", provider, page, [new ModulePurchase(organization, "reports", 2)], catalog);
    }

    private sealed class TestCompletions(SubscriptionChangeJournalRequest request) : ICheckoutCompletionReader
    {
        public bool Missing { get; set; }
        public bool WrongSubscription { get; set; }
        public Task<CheckoutCompletion?> FindAsync(Guid accountId, string customerReference, string sessionReference, CancellationToken cancellationToken)
        {
            Assert.Equal(request.Provider.AccountId, accountId);
            Assert.Equal(request.Provider.CustomerReference, customerReference);
            Assert.Equal(request.SessionReference, sessionReference);
            return Task.FromResult(Missing ? null : new CheckoutCompletion(sessionReference,
                WrongSubscription ? "sub_other" : request.Provider.SubscriptionReference,
                new CheckoutProposal(Guid.NewGuid(), true, request.Purchases), DateTimeOffset.UtcNow, "unpaid"));
        }
    }

    private sealed class TestJournal : ISubscriptionChangeJournal
    {
        public SubscriptionChangeClaim Claim { get; set; } = new(SubscriptionChangeClaimStatus.Acquired, Guid.NewGuid());
        public bool AcceptResponse { get; set; } = true;
        public string? RequestData { get; private set; }
        public Guid? RecordedLease { get; private set; }
        public SubscriptionChangeAcknowledgement? RecordedObservation { get; private set; }
        public Task<SubscriptionChangeJournalEntry?> FindAsync(Guid accountId, Guid operationId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<SubscriptionChangeClaim> ClaimAsync(Guid accountId, string subscriptionReference, Guid operationId, string requestData,
            CancellationToken cancellationToken)
        {
            RequestData = requestData;
            return Task.FromResult(Claim);
        }
        public Task<bool> MarkSubmittedAsync(Guid accountId, Guid operationId, Guid leaseId, SubscriptionChangeAcknowledgement acknowledgement,
            CancellationToken cancellationToken)
        {
            RecordedLease = leaseId;
            RecordedObservation = acknowledgement;
            return Task.FromResult(AcceptResponse);
        }
    }

    private sealed class TestSubmitter : ISubscriptionChangeSubmitter
    {
        public TestJournal? Journal { get; set; }
        public Exception? Failure { get; set; }
        public StripeSubscriptionChangeSubmission? Sent { get; private set; }
        public SubscriptionChangeAcknowledgement Observation { get; } = new(false, null, true, "in_test");
        public Task<SubscriptionChangeAcknowledgement> SubmitAsync(StripeSubscriptionChangeSubmission request, CancellationToken cancellationToken)
        {
            if (Journal is not null)
                Assert.NotNull(Journal.RequestData);
            Sent = request;
            if (Failure is not null)
                throw Failure;
            return Task.FromResult(Observation);
        }
    }
}
