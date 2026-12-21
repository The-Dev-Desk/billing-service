using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.Metrics;
using Billing.Api.Features.StripeWebhooks;
using Billing.Application.Payments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises the worker's bounded reconciliation metrics.</summary>
public sealed class WebhookReconciliationMetricsTests
{
    /// <summary>Counts committed outcomes from each processor without polling or identifier labels.</summary>
    [Fact]
    public async Task Worker_RecordsEachProcessorOutcome()
    {
        using var meter = new Meter("Billing.WebhookReconciliation.Tests");
        using var listener = new MeterListener();
        var measurements = new ConcurrentQueue<(string Instrument, long Value, string? Projection, string? Outcome, int TagCount)>();
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            string? projection = null;
            string? outcome = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "projection")
                    projection = tag.Value as string;
                if (tag.Key == "outcome")
                    outcome = tag.Value as string;
            }
            measurements.Enqueue((instrument.Name, value, projection, outcome, tags.Length));
            if (instrument.Name == "billing.webhook.reconciliation.cycles")
                recorded.TrySetResult();
        });
        listener.Start();
        using var metrics = new WebhookReconciliationMetrics(meter);
        using var services = new ServiceCollection()
            .AddSingleton<IRefundEventProcessor>(new Processor(WebhookEventProcessResult.Refreshed))
            .AddSingleton<IDisputeEventProcessor>(new Processor(WebhookEventProcessResult.RetryScheduled))
            .AddSingleton<ICheckoutCompletionEventProcessor>(new Processor(WebhookEventProcessResult.Failed))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billing:WebhookProcessing:Enabled"] = "true"
        }).Build();
        using var worker = new WebhookReconciliationWorker(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            NullLogger<WebhookReconciliationWorker>.Instance, metrics);

        await worker.StartAsync(CancellationToken.None);
        await recorded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);

        var all = measurements.ToArray();
        var items = all.Where(item => item.Instrument == "billing.webhook.reconciliation.attempts").ToArray();
        Assert.Equal(3, items.Length);
        Assert.All(items, item =>
        {
            Assert.Equal("billing.webhook.reconciliation.attempts", item.Instrument);
            Assert.Equal(1, item.Value);
            Assert.Equal(2, item.TagCount);
        });
        Assert.Contains(items, item => item.Projection == "refund" && item.Outcome == "processed");
        Assert.Contains(items, item => item.Projection == "dispute" && item.Outcome == "retry");
        Assert.Contains(items, item => item.Projection == "checkout" && item.Outcome == "failed");
        Assert.Contains(all, item => item.Instrument == "billing.webhook.reconciliation.cycles" && item.Value == 1 && item.TagCount == 0);
        Assert.DoesNotContain(all, item => item.Instrument == "billing.webhook.reconciliation.database_failures");
    }

    /// <summary>Reports a transient SQL failure without claiming that the worker completed a cycle.</summary>
    [Fact]
    public async Task Worker_RecordsTransientDatabaseFailureWithoutCompletedCycle()
    {
        using var meter = new Meter("Billing.WebhookReconciliation.Tests.DatabaseFailure");
        using var listener = new MeterListener();
        var measurements = new ConcurrentQueue<(string Instrument, long Value, int TagCount)>();
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            measurements.Enqueue((instrument.Name, value, tags.Length));
            if (instrument.Name == "billing.webhook.reconciliation.database_failures")
                recorded.TrySetResult();
        });
        listener.Start();
        using var metrics = new WebhookReconciliationMetrics(meter);
        using var services = new ServiceCollection()
            .AddSingleton<IRefundEventProcessor>(new FailingProcessor())
            .AddSingleton<IDisputeEventProcessor>(new Processor(WebhookEventProcessResult.Idle))
            .AddSingleton<ICheckoutCompletionEventProcessor>(new Processor(WebhookEventProcessResult.Idle))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billing:WebhookProcessing:Enabled"] = "true"
        }).Build();
        using var worker = new WebhookReconciliationWorker(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            NullLogger<WebhookReconciliationWorker>.Instance, metrics);

        await worker.StartAsync(CancellationToken.None);
        await recorded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);

        var failure = Assert.Single(measurements);
        Assert.Equal("billing.webhook.reconciliation.database_failures", failure.Instrument);
        Assert.Equal(1, failure.Value);
        Assert.Equal(0, failure.TagCount);
    }

    /// <summary>Ignores idle and contended polls and rejects unexpected values.</summary>
    [Fact]
    public void Record_IgnoresPollsAndRejectsUnknownCategories()
    {
        using var meter = new Meter("Billing.WebhookReconciliation.Tests.Polls");
        using var listener = new MeterListener();
        var count = 0;
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => count++);
        listener.Start();
        using var metrics = new WebhookReconciliationMetrics(meter);

        metrics.Record(WebhookProjection.Refund, WebhookEventProcessResult.Idle);
        metrics.Record(WebhookProjection.Refund, WebhookEventProcessResult.Busy);
        Assert.Equal(0, count);
        Assert.Throws<ArgumentOutOfRangeException>(() => metrics.Record((WebhookProjection)99, WebhookEventProcessResult.Failed));
        Assert.Throws<ArgumentOutOfRangeException>(() => metrics.Record(WebhookProjection.Refund, (WebhookEventProcessResult)99));
    }

    /// <summary>Does not process events or emit attempt measurements when the worker is disabled.</summary>
    [Fact]
    public async Task Worker_DisabledDoesNotProcessOrRecord()
    {
        using var meter = new Meter("Billing.WebhookReconciliation.Tests.Disabled");
        using var listener = new MeterListener();
        var count = 0;
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (ReferenceEquals(instrument.Meter, meter))
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => count++);
        listener.Start();
        using var metrics = new WebhookReconciliationMetrics(meter);
        using var services = new ServiceCollection().BuildServiceProvider();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billing:WebhookProcessing:Enabled"] = "false"
        }).Build();
        using var worker = new WebhookReconciliationWorker(services.GetRequiredService<IServiceScopeFactory>(), configuration,
            NullLogger<WebhookReconciliationWorker>.Instance, metrics);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(0, count);
    }

    private sealed class Processor(WebhookEventProcessResult first) : IRefundEventProcessor, IDisputeEventProcessor, ICheckoutCompletionEventProcessor
    {
        private int calls;

        public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Interlocked.Increment(ref calls) == 1 ? first : WebhookEventProcessResult.Idle);
    }

    private sealed class FailingProcessor : IRefundEventProcessor
    {
        public Task<WebhookEventProcessResult> ProcessNextAsync(CancellationToken cancellationToken) => throw new TransientDatabaseException();
    }

    private sealed class TransientDatabaseException : DbException
    {
        public override bool IsTransient => true;
    }
}
