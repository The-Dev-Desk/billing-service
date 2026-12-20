using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Stripe;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises the development webhook endpoint against SQL Server.</summary>
[Collection("BillingSql")]
public sealed class StripeWebhookEndpointTests
{
    private const string Secret = "whsec_test_not_a_real_secret";
    private readonly SqlFixture fixture;

    /// <summary>Creates endpoint tests using an isolated SQL database.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public StripeWebhookEndpointTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Stores an authenticated event once even when delivery is retried.</summary>
    [Fact]
    public async Task Receive_RecordsSignedEventAndDeduplicatesRetries()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = Payload(eventId, false);
        var signature = Sign(payload);

        using var first = await SendAsync(client, payload, signature);
        using var second = await SendAsync(client, payload, signature);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        await using var context = fixture.CreateContext();
        var stored = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId);
        Assert.Equal(payload, stored.Payload);
        Assert.Equal("customer.created", stored.EventType);
    }

    /// <summary>Rejects invalid signatures and events from the wrong Stripe mode.</summary>
    [Fact]
    public async Task Receive_RejectsInvalidSignaturesAndLiveEvents()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = Payload(eventId, false);
        var livePayload = Payload($"evt_{Guid.NewGuid():N}", true);

        using var invalid = await SendAsync(client, payload + " ", Sign(payload));
        using var wrongMode = await SendAsync(client, livePayload, Sign(livePayload));

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongMode.StatusCode);
        await using var context = fixture.CreateContext();
        Assert.False(await context.Set<StripeWebhookRecord>().AnyAsync(item => item.Reference == eventId));
    }

    /// <summary>Rejects oversized request bodies before webhook verification.</summary>
    [Fact]
    public async Task Receive_RejectsOversizedBody()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await SendAsync(client, new string('x', 1024 * 1024 + 1), "t=1,v1=invalid");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    /// <summary>Enforces the body limit even when the sender does not provide a content length.</summary>
    [Fact]
    public async Task Receive_RejectsOversizedStream()
    {
        await using var factory = CreateFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/webhooks/stripe");
        request.Headers.Add("Stripe-Signature", "t=1,v1=invalid");
        request.Content = new UnknownLengthContent(new byte[1024 * 1024 + 1]);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    /// <summary>Does not acknowledge an event when durable storage fails.</summary>
    [Fact]
    public async Task Receive_ReturnsServerErrorWhenInboxFails()
    {
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IWebhookInbox>();
                services.AddScoped<IWebhookInbox, FailingInbox>();
            }));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var payload = Payload($"evt_{Guid.NewGuid():N}", false);

        using var response = await SendAsync(client, payload, Sign(payload));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>Does not permit the incomplete receiver to be enabled outside Development.</summary>
    [Fact]
    public void Receiver_CannotBeEnabledInProduction()
    {
        using var factory = CreateFactory("Production");

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    /// <summary>Retries transient database failures without terminating the host.</summary>
    /// <param name="failInvoice">Whether the invoice processor fails instead of the subscription processor.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reconciler_RetriesTransientDatabaseFailure(bool failInvoice)
    {
        var subscriptions = new TestSubscriptionProcessor(!failInvoice);
        var invoices = new TestInvoiceProcessor(failInvoice);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISubscriptionEventProcessor>();
                services.RemoveAll<IInvoiceEventProcessor>();
                services.AddSingleton<ISubscriptionEventProcessor>(subscriptions);
                services.AddSingleton<IInvoiceEventProcessor>(invoices);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        await subscriptions.Success.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await invoices.Success.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True((failInvoice ? invoices.Calls : subscriptions.Calls) >= 2);
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    /// <summary>Stops the host on a non-transient database error rather than retrying indefinitely.</summary>
    [Fact]
    public async Task Reconciler_DoesNotSwallowNonTransientDatabaseFailure()
    {
        var processor = new NonTransientSubscriptionProcessor();
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISubscriptionEventProcessor>();
                services.AddSingleton<ISubscriptionEventProcessor>(processor);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = factory.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => stopped.TrySetResult());

        processor.Proceed.TrySetResult();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(1, processor.Calls);
    }

    /// <summary>Processes a verified subscription event into a snapshot without contacting Stripe.</summary>
    [Fact]
    public async Task Receiver_ReconcilesSubscriptionEventInBackground()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var subscription = $"sub_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var source = new TestSubscriptionSource(subscription, customer);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISubscriptionStateSource>();
                services.AddSingleton<ISubscriptionStateSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "customer.subscription.updated",
            data = new { @object = new { id = subscription, @object = "subscription" } }
        });

        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        SubscriptionSnapshotRecord? snapshot = null;
        while (DateTimeOffset.UtcNow < deadline && snapshot is null)
        {
            await using var context = fixture.CreateContext();
            snapshot = await context.Set<SubscriptionSnapshotRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.Reference == subscription);
            if (snapshot is null)
                await Task.Delay(100);
        }
        Assert.NotNull(snapshot);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal("active", snapshot.Status);
        Assert.Equal(eventId, snapshot.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Processes a verified invoice event into a snapshot without contacting Stripe.</summary>
    [Fact]
    public async Task Receiver_ReconcilesInvoiceEventInBackground()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var invoice = $"in_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var source = new TestInvoiceSource(invoice, customer);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IInvoiceStateSource>();
                services.AddSingleton<IInvoiceStateSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "invoice.paid",
            data = new { @object = new { id = invoice, @object = "invoice" } }
        });

        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        InvoiceSnapshotRecord? snapshot = null;
        while (DateTimeOffset.UtcNow < deadline && snapshot is null)
        {
            await using var context = fixture.CreateContext();
            snapshot = await context.Set<InvoiceSnapshotRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.Reference == invoice);
            if (snapshot is null)
                await Task.Delay(100);
        }
        Assert.NotNull(snapshot);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal("paid", snapshot.Status);
        Assert.Equal(1500, snapshot.AmountPaid);
        Assert.Equal(eventId, snapshot.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Processes a verified payment intent event into a snapshot without contacting Stripe.</summary>
    [Fact]
    public async Task Receiver_ReconcilesPaymentIntentEventInBackground()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var intent = $"pi_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var source = new TestPaymentIntentSource(intent, customer);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPaymentIntentStateSource>();
                services.AddSingleton<IPaymentIntentStateSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "payment_intent.succeeded",
            data = new { @object = new { id = intent, @object = "payment_intent" } }
        });

        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        PaymentIntentSnapshotRecord? snapshot = null;
        while (DateTimeOffset.UtcNow < deadline && snapshot is null)
        {
            await using var context = fixture.CreateContext();
            snapshot = await context.Set<PaymentIntentSnapshotRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.Reference == intent);
            if (snapshot is null)
                await Task.Delay(100);
        }
        Assert.NotNull(snapshot);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal("succeeded", snapshot.Status);
        Assert.Equal(1500, snapshot.AmountReceived);
        Assert.Equal(eventId, snapshot.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Processes a verified refund event into a snapshot without contacting Stripe.</summary>
    [Fact]
    public async Task Receiver_ReconcilesRefundEventInBackground()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var refund = $"re_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var source = new TestRefundSource(refund, customer);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRefundStateSource>();
                services.AddSingleton<IRefundStateSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "refund.created",
            data = new { @object = new { id = refund, @object = "refund" } }
        });

        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        RefundSnapshotRecord? snapshot = null;
        while (DateTimeOffset.UtcNow < deadline && snapshot is null)
        {
            await using var context = fixture.CreateContext();
            snapshot = await context.Set<RefundSnapshotRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.Reference == refund);
            if (snapshot is null)
                await Task.Delay(100);
        }
        Assert.NotNull(snapshot);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal("succeeded", snapshot.Status);
        Assert.Equal(500, snapshot.Amount);
        Assert.Equal(eventId, snapshot.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Processes a verified dispute event in the background without contacting Stripe.</summary>
    [Fact]
    public async Task Receiver_ReconcilesDisputeEventInBackground()
    {
        var accountId = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var dispute = $"du_{Guid.NewGuid():N}";
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = Guid.NewGuid() });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, claim.LeaseId!.Value, customer, null, CancellationToken.None));
        var source = new TestDisputeSource(dispute, customer);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDisputeStateSource>();
                services.AddSingleton<IDisputeStateSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "charge.dispute.created",
            data = new { @object = new { id = dispute, @object = "dispute" } }
        });
        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        DisputeSnapshotRecord? snapshot = null;
        while (DateTimeOffset.UtcNow < deadline && snapshot is null)
        {
            await using var context = fixture.CreateContext();
            snapshot = await context.Set<DisputeSnapshotRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.Reference == dispute);
            if (snapshot is null)
                await Task.Delay(100);
        }
        Assert.NotNull(snapshot);
        Assert.Equal(accountId, snapshot.BillingAccountId);
        Assert.Equal(0, snapshot.EvidenceDueUnixSeconds);
        Assert.Equal(eventId, snapshot.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Associates a signed Checkout completion event with the journaled proposal in the background.</summary>
    [Fact]
    public async Task Receiver_ReconcilesCheckoutCompletionInBackground()
    {
        var accountId = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var customer = $"cus_{Guid.NewGuid():N}";
        var session = $"cs_test_{Guid.NewGuid():N}";
        var subscription = $"sub_{Guid.NewGuid():N}";
        var operation = Guid.NewGuid();
        await using (var context = fixture.CreateContext())
        {
            context.BillingAccounts.Add(new BillingAccountRecord { Id = accountId, AuthorityOrganizationId = organization });
            await context.SaveChangesAsync();
        }
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var customerClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Customer, accountId, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Customer, accountId, customerClaim.LeaseId!.Value, customer, null, CancellationToken.None));
        var request = JsonSerializer.Serialize(new { version = 2, items = new[]
        {
            new { OrganizationId = organization, ModuleCode = "reports", Seats = 2, PriceReference = "price_reports" }
        } });
        var checkoutClaim = await journal.ClaimAsync(accountId, ExternalOperationKind.Checkout, operation, request, CancellationToken.None);
        Assert.True(await journal.CompleteAsync(accountId, ExternalOperationKind.Checkout, operation, checkoutClaim.LeaseId!.Value,
            session, "https://checkout.stripe.com/c/pay/test", CancellationToken.None));
        var source = new TestCheckoutCompletionSource(session, customer, subscription);
        await using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(ProcessingSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICheckoutStatusSource>();
                services.AddSingleton<ICheckoutStatusSource>(source);
            });
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var eventId = $"evt_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id = eventId, @object = "event", api_version = StripeConfiguration.ApiVersion, created = 1700000000,
            livemode = false, type = "checkout.session.completed",
            data = new { @object = new { id = session, @object = "checkout.session" } }
        });
        using var response = await SendAsync(client, payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        CheckoutCompletionRecord? completion = null;
        while (DateTimeOffset.UtcNow < deadline && completion is null)
        {
            await using var context = fixture.CreateContext();
            completion = await context.Set<CheckoutCompletionRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.SessionReference == session);
            if (completion is null)
                await Task.Delay(100);
        }
        Assert.NotNull(completion);
        Assert.Equal(accountId, completion.BillingAccountId);
        Assert.Equal(subscription, completion.SubscriptionReference);
        Assert.Equal(request, completion.RequestData);
        Assert.Equal(eventId, completion.LastEventReference);
        await using var verify = fixture.CreateContext();
        Assert.Equal("processed", (await verify.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == eventId)).ProcessingState);
    }

    /// <summary>Rejects unsafe subscription processor startup configurations.</summary>
    [Theory]
    [InlineData("Production", "Billing:Stripe:SecretKey", "sk_test_fake")]
    [InlineData("Development", "Billing:Accounts:Enabled", "false")]
    [InlineData("Development", "Billing:Webhooks:Enabled", "false")]
    [InlineData("Development", "Billing:Stripe:LiveMode", "true")]
    [InlineData("Development", "Billing:Stripe:SecretKey", "sk_live_not_a_real_key")]
    public void Reconciler_RejectsUnsafeStartup(string environment, string setting, string value)
    {
        var settings = ProcessingSettings();
        settings[setting] = value;
        using var factory = CreateFactory(environment).WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings)));
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    private sealed class TestPaymentIntentSource(string intent, string customer) : IPaymentIntentStateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderPaymentIntentState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(intent, reference);
            Started.TrySetResult();
            return Task.FromResult(new ProviderPaymentIntentState(customer, new PaymentIntentView(intent, "succeeded", "usd", 1500, 1500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000))));
        }
    }

    private sealed class TestInvoiceSource(string invoice, string customer) : IInvoiceStateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderInvoiceState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(invoice, reference);
            Started.TrySetResult();
            return Task.FromResult(new ProviderInvoiceState(customer, new InvoiceView(invoice, null, "paid", "usd", 1500, 1500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000), null)));
        }
    }

    private sealed class TestCheckoutCompletionSource(string session, string customer, string subscription) : ICheckoutStatusSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Assert.Equal(session, reference);
            Assert.Equal(customer, customerReference);
            Started.TrySetResult();
            return Task.FromResult(new CheckoutSessionStatus(session, "complete", "unpaid", subscription));
        }
    }

    private sealed class TestDisputeSource(string dispute, string customer) : IDisputeStateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderDisputeState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(dispute, reference);
            Started.TrySetResult();
            return Task.FromResult(new ProviderDisputeState(dispute, customer, "ch_test_1", "pi_test_1", "needs_response", "usd", 500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000), 0));
        }
    }

    private sealed class TestRefundSource(string refund, string customer) : IRefundStateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderRefundState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(refund, reference);
            Started.TrySetResult();
            return Task.FromResult(new ProviderRefundState(refund, customer, "ch_test_1", "pi_test_1", "succeeded", "usd", 500,
                DateTimeOffset.FromUnixTimeSeconds(1700000000)));
        }
    }

    private static Dictionary<string, string?> ProcessingSettings() => new()
    {
        ["Billing:WebhookProcessing:Enabled"] = "true",
        ["Billing:Accounts:Enabled"] = "true",
        ["Billing:Identity:Authority"] = "https://issuer.example.test/",
        ["Billing:Identity:Origin"] = "https://identity.example.test/",
        ["Billing:Identity:Audience"] = "https://billing.example.test/",
        ["Billing:Identity:MfaClaimNamespace"] = "https://claims.example.test/",
        ["Billing:Identity:AllowedClients:0"] = "test-client",
        ["Billing:Stripe:SecretKey"] = "sk_test_fake"
    };

    /// <summary>Does not permit development ingestion in Stripe live mode.</summary>
    [Fact]
    public void Receiver_CannotBeEnabledInLiveMode()
    {
        using var factory = CreateFactory("Development").WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Billing:Stripe:LiveMode"] = "true" })));

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    private sealed class TestSubscriptionSource(string subscription, string customer) : ISubscriptionStateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderSubscriptionState> GetAsync(string reference, CancellationToken cancellationToken)
        {
            Assert.Equal(subscription, reference);
            Started.TrySetResult();
            return Task.FromResult(new ProviderSubscriptionState(subscription, customer, "active", false, null, null, null));
        }
    }

    private WebApplicationFactory<Program> CreateFactory(string environment) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Billing:Webhooks:Enabled"] = "true",
                ["Billing:Stripe:LiveMode"] = "false",
                ["Billing:Stripe:WebhookSecret"] = Secret,
                ["ConnectionStrings:Billing"] = fixture.ConnectionString
            }));
        });

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string payload, string signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/webhooks/stripe");
        request.Headers.Add("Stripe-Signature", signature);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static string Payload(string id, bool liveMode) => JsonSerializer.Serialize(new
    {
        id,
        @object = "event",
        api_version = StripeConfiguration.ApiVersion,
        created = 1700000000,
        livemode = liveMode,
        type = "customer.created",
        data = new { @object = new { id = "cus_test_1", @object = "customer" } }
    });

    private static string Sign(string payload)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var bytes = Encoding.UTF8.GetBytes($"{timestamp}.{payload}");
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), bytes);
        return $"t={timestamp},v1={Convert.ToHexString(signature).ToLowerInvariant()}";
    }

    private sealed class FailingInbox : IWebhookInbox
    {
        public Task<WebhookEnqueueResult> RecordAsync(VerifiedProviderEvent providerEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Test storage failure.");
    }

    private sealed class TestSubscriptionProcessor(bool failOnce) : ISubscriptionEventProcessor
    {
        private readonly TestProcessorState state = new(failOnce);
        public int Calls => state.Calls;
        public TaskCompletionSource Success => state.Success;
        public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) => state.ProcessAsync();
    }

    private sealed class TestInvoiceProcessor(bool failOnce) : IInvoiceEventProcessor
    {
        private readonly TestProcessorState state = new(failOnce);
        public int Calls => state.Calls;
        public TaskCompletionSource Success => state.Success;
        public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) => state.ProcessAsync();
    }

    private sealed class TestProcessorState(bool failOnce)
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public TaskCompletionSource Success { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<WebhookEventProcessResult> ProcessAsync()
        {
            if (Interlocked.Increment(ref calls) == 1 && failOnce)
                throw new TestTransientDbException();
            Success.TrySetResult();
            return Task.FromResult(WebhookEventProcessResult.Idle);
        }
    }

    private sealed class TestTransientDbException : DbException
    {
        public override bool IsTransient => true;
    }

    private sealed class NonTransientSubscriptionProcessor : ISubscriptionEventProcessor
    {
        public int Calls { get; private set; }
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken)
        {
            Calls++;
            await Proceed.Task.WaitAsync(cancellationToken);
            throw new TestNonTransientDbException();
        }
    }

    private sealed class TestNonTransientDbException : DbException;

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
