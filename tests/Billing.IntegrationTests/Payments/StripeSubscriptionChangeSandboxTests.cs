using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;
using Xunit;

namespace Billing.IntegrationTests.Payments;

/// <summary>Runs a Stripe sandbox test only after an explicit process-level opt-in.</summary>
public sealed class StripeSandboxFactAttribute : FactAttribute
{
    /// <summary>Skips external sandbox tests unless they were explicitly enabled before test discovery.</summary>
    public StripeSandboxFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("BILLING_STRIPE_SANDBOX_TESTS"), "true", StringComparison.Ordinal))
            Skip = "Stripe sandbox tests require explicit opt-in and dedicated test-mode configuration.";
    }
}

/// <summary>Verifies the unexposed change submitter against an explicitly configured Stripe sandbox.</summary>
public sealed class StripeSubscriptionChangeSandboxTests
{
    /// <summary>Exercises paid, declined, and recovered test-mode subscription changes using a synthetic customer.</summary>
    [StripeSandboxFact]
    [Trait("Category", "StripeSandbox")]
    public async Task Submit_HandlesPaidAndPendingChangesInSandbox()
    {
        var key = RequiredSetting("BILLING_STRIPE_SANDBOX_KEY");
        var firstPrice = RequiredSetting("BILLING_STRIPE_SANDBOX_PRICE_ONE");
        var secondPrice = RequiredSetting("BILLING_STRIPE_SANDBOX_PRICE_TWO");
        Assert.True(key.StartsWith("sk_test_", StringComparison.Ordinal) && key.Length > 8, "A full Stripe test-mode key is required.");
        Assert.True(firstPrice.StartsWith("price_", StringComparison.Ordinal) && secondPrice.StartsWith("price_", StringComparison.Ordinal) &&
            !string.Equals(firstPrice, secondPrice, StringComparison.Ordinal), "Two distinct sandbox price references are required.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var client = new StripeClient(key, httpClient: new SystemNetHttpClient(http, maxNetworkRetries: 0));
        var customers = new CustomerService(client);
        var methods = new PaymentMethodService(client);
        var subscriptions = new SubscriptionService(client);
        var invoices = new InvoiceService(client);
        var events = new EventService(client);
        var submitter = new StripeSubscriptionChangeSubmitter(client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var probeId = Guid.NewGuid();
        Customer? customer = null;

        try
        {
            await ProviderAsync(async () =>
            {
                await new StripeCheckoutPriceValidator(client).ValidateAsync([firstPrice, secondPrice], token);
                return true;
            }, "price validation");
            customer = await ProviderAsync(() => customers.CreateAsync(new CustomerCreateOptions
            {
                Description = "Billing isolated subscription-change sandbox test",
                Metadata = new Dictionary<string, string> { ["billing_sandbox_probe"] = probeId.ToString("N") }
            }, cancellationToken: token), $"customer creation (probe {probeId:N})");
            Assert.False(customer.Livemode);
            var successful = await ProviderAsync(() => methods.CreateAsync(new PaymentMethodCreateOptions
            {
                Type = "card", Card = new PaymentMethodCardOptions { Token = "tok_visa" }
            }, cancellationToken: token), "test payment method creation");
            successful = await ProviderAsync(() => methods.AttachAsync(successful.Id,
                new PaymentMethodAttachOptions { Customer = customer.Id }, cancellationToken: token), "test payment method attachment");
            await ProviderAsync(() => customers.UpdateAsync(customer.Id, new CustomerUpdateOptions
            {
                InvoiceSettings = new CustomerInvoiceSettingsOptions { DefaultPaymentMethod = successful.Id }
            }, cancellationToken: token), "customer payment method update");
            var original = await ProviderAsync(() => subscriptions.CreateAsync(new SubscriptionCreateOptions
            {
                Customer = customer.Id,
                PaymentBehavior = "error_if_incomplete",
                Items = [new SubscriptionItemOptions { Price = firstPrice, Quantity = 1 }]
            }, cancellationToken: token), "subscription creation");
            Assert.False(original.Livemode);
            Assert.Equal("active", original.Status);
            Assert.True(string.Equals(customer.Id, original.CustomerId, StringComparison.Ordinal));
            Assert.NotNull(original.LatestInvoiceId);
            var originalItem = Assert.Single(original.Items.Data);
            Assert.True(string.Equals(firstPrice, originalItem.Price.Id, StringComparison.Ordinal));
            var billingState = await ProviderAsync(() => new StripeSeatBillingStateSource(client)
                .GetAsync(customer.Id, original.Id, token), "subscription billing state lookup");
            Assert.Equal("active", billingState.Subscription.Status);
            Assert.NotNull(billingState.LatestInvoice);
            Assert.Equal("paid", billingState.LatestInvoice.Status);
            var matchesLatestInvoice = string.Equals(original.LatestInvoiceId, billingState.LatestInvoice.Reference, StringComparison.Ordinal);
            Assert.True(matchesLatestInvoice, "The observed invoice was not the subscription's latest invoice.");
            var initialInvoice = await ProviderAsync(() => invoices.GetAsync(original.LatestInvoiceId, cancellationToken: token), "initial invoice lookup");
            Assert.Equal("paid", initialInvoice.Status);
            Assert.NotNull(initialInvoice.Lines);
            Assert.False(initialInvoice.Lines.HasMore);
            var initialLine = Assert.Single(initialInvoice.Lines.Data);
            Assert.True(initialLine.RawJsonElement is { ValueKind: JsonValueKind.Object });
            var line = initialLine.RawJsonElement!.Value;
            var parent = line.GetProperty("parent");
            Assert.Equal("subscription_item_details", parent.GetProperty("type").GetString());
            var itemDetails = parent.GetProperty("subscription_item_details");
            Assert.False(itemDetails.GetProperty("proration").GetBoolean());
            Assert.True(SameValue(originalItem.Id, itemDetails.GetProperty("subscription_item").GetString()), "Invoice line item did not match the subscription item.");
            Assert.True(SameValue(firstPrice, line.GetProperty("pricing").GetProperty("price_details").GetProperty("price").GetString()),
                "Invoice line price did not match the subscription price.");
            Assert.Equal(1, line.GetProperty("quantity").GetInt64());
            Assert.Equal("1", line.GetProperty("quantity_decimal").GetString());
            var period = line.GetProperty("period");
            var itemData = originalItem.RawJsonElement!.Value;
            Assert.Equal(itemData.GetProperty("current_period_start").GetInt64(), period.GetProperty("start").GetInt64());
            Assert.Equal(itemData.GetProperty("current_period_end").GetInt64(), period.GetProperty("end").GetInt64());
            var lineSource = new StripeSeatInvoiceLineSource(client);
            var initialObservation = await ProviderAsync(() => lineSource.GetAsync(customer.Id, original.Id, initialInvoice.Id, token), "initial invoice-line observation");
            Assert.False(initialObservation.HasOtherLines);
            var observedInitial = Assert.Single(initialObservation.Lines);
            Assert.True(SameValue(originalItem.Id, observedInitial.ItemReference), "Observed initial item did not match.");
            Assert.True(SameValue(firstPrice, observedInitial.PriceReference), "Observed initial price did not match.");
            Assert.False(observedInitial.IsProration);
            Assert.Equal(1, observedInitial.Quantity);
            Assert.Equal(period.GetProperty("start").GetInt64(), observedInitial.PeriodStart.ToUnixTimeSeconds());
            Assert.Equal(period.GetProperty("end").GetInt64(), observedInitial.PeriodEnd.ToUnixTimeSeconds());

            var accountId = Guid.NewGuid();
            var paidRequest = new StripeSubscriptionChangeSubmission(accountId, Guid.NewGuid(), customer.Id, original.Id,
                [new SubscriptionChangeItem(null, secondPrice, 1, false)]);
            var eventStart = original.Created;
            var preview = await ProviderAsync(() => new StripeSubscriptionChangePreviewSource(client, TimeProvider.System)
                .PreviewAsync(customer.Id, original.Id, paidRequest.Items, token), "change invoice preview");
            Assert.Equal(original.Id, preview.SubscriptionReference);
            var afterPreview = await ProviderAsync(() => subscriptions.GetAsync(original.Id, cancellationToken: token), "post-preview subscription lookup");
            Assert.Single(afterPreview.Items.Data);
            Assert.Equal(original.LatestInvoiceId, afterPreview.LatestInvoiceId);
            var paid = await ProviderAsync(() => submitter.SubmitAsync(paidRequest, token), "paid change submission");
            var replay = await ProviderAsync(() => submitter.SubmitAsync(paidRequest, token), "paid change replay");
            Assert.True(paid == replay, "The idempotent replay returned a different observation.");
            Assert.False(paid.HasPendingUpdate);
            Assert.True(paid.LatestInvoiceReported && paid.LatestInvoiceReference is not null);
            Assert.False(string.Equals(original.LatestInvoiceId, paid.LatestInvoiceReference, StringComparison.Ordinal),
                "The change did not produce a new invoice.");
            var paidInvoice = await ProviderAsync(() => invoices.GetAsync(paid.LatestInvoiceReference!, cancellationToken: token), "paid invoice lookup");
            Assert.False(paidInvoice.Livemode);
            Assert.Equal("paid", paidInvoice.Status);
            Assert.Equal(paidInvoice.Currency, preview.Currency);
            Assert.True(paidInvoice.AmountPaid > 0 && string.Equals(customer.Id, paidInvoice.CustomerId, StringComparison.Ordinal));
            var expectedKey = StripeOperationHelpers.Request("subscription-change", accountId, paidRequest.OperationId).IdempotencyKey;
            var paidEvents = await FindEventsAsync(events, eventStart, ["invoice.created", "customer.subscription.updated"],
                items => items.Any(item => IsInvoice(item, "invoice.created", paidInvoice.Id) && HasKey(item, expectedKey)) &&
                    items.Any(item => IsSubscription(item, "customer.subscription.updated", original.Id) && HasKey(item, expectedKey)), token);
            Assert.True(paidEvents.Any(item => IsInvoice(item, "invoice.created", paidInvoice.Id) && HasKey(item, expectedKey)),
                "The synthetic paid invoice creation event did not report the submission key.");
            var paidCreatedMatches = paidEvents.Where(item => IsInvoice(item, "invoice.created", paidInvoice.Id) && HasKey(item, expectedKey)).ToArray();
            Assert.True(paidCreatedMatches.Length == 1, "Expected one synthetic paid invoice-created event.");
            var paidCreatedEvent = paidCreatedMatches[0];
            var paidEventInvoice = Assert.IsType<Invoice>(paidCreatedEvent.Data.Object);
            Assert.False(paidEventInvoice.Livemode);
            Assert.True(SameValue(customer.Id, paidEventInvoice.CustomerId), "The paid invoice event customer did not match.");
            Assert.True(paidEventInvoice.RawJsonElement is { ValueKind: JsonValueKind.Object });
            Assert.True(SameValue(original.Id, StripeInvoiceReader.ReadSubscriptionReference(paidEventInvoice.RawJsonElement!.Value)),
                "The paid invoice event subscription did not match.");
            Assert.True(paidEvents.Any(item => IsSubscription(item, "customer.subscription.updated", original.Id) && HasKey(item, expectedKey)),
                "The synthetic subscription update event did not report the submission key.");
            var changed = await ProviderAsync(() => subscriptions.GetAsync(original.Id, cancellationToken: token), "changed subscription lookup");
            Assert.Equal(2, changed.Items.Data.Count);
            var firstItem = Assert.Single(changed.Items.Data, item => string.Equals(item.Price.Id, firstPrice, StringComparison.Ordinal));
            Assert.Equal(1, firstItem.Quantity);
            var secondItem = Assert.Single(changed.Items.Data, item => string.Equals(item.Price.Id, secondPrice, StringComparison.Ordinal));
            Assert.Equal(1, secondItem.Quantity);
            Assert.NotNull(paidInvoice.Lines);
            Assert.False(paidInvoice.Lines.HasMore);
            var addedLine = Assert.Single(paidInvoice.Lines.Data).RawJsonElement!.Value;
            var addedDetails = addedLine.GetProperty("parent").GetProperty("subscription_item_details");
            Assert.True(addedDetails.GetProperty("proration").GetBoolean());
            Assert.True(SameValue(secondItem.Id, addedDetails.GetProperty("subscription_item").GetString()), "Added line did not match the subscription item.");
            Assert.True(SameValue(secondPrice, addedLine.GetProperty("pricing").GetProperty("price_details").GetProperty("price").GetString()),
                "Added line did not match the subscription price.");
            Assert.Equal("1", addedLine.GetProperty("quantity_decimal").GetString());
            Assert.Equal(secondItem.RawJsonElement!.Value.GetProperty("current_period_end").GetInt64(),
                addedLine.GetProperty("period").GetProperty("end").GetInt64());
            var addedObservation = await ProviderAsync(() => lineSource.GetAsync(customer.Id, original.Id, paidInvoice.Id, token), "added invoice-line observation");
            Assert.False(addedObservation.HasOtherLines);
            var observedAdded = Assert.Single(addedObservation.Lines);
            Assert.True(SameValue(secondItem.Id, observedAdded.ItemReference), "Observed added item did not match.");
            Assert.True(SameValue(secondPrice, observedAdded.PriceReference), "Observed added price did not match.");
            Assert.True(observedAdded.IsProration);
            Assert.Equal(1, observedAdded.Quantity);

            var decline = await ProviderAsync(() => methods.AttachAsync("pm_card_chargeCustomerFail",
                new PaymentMethodAttachOptions { Customer = customer.Id }, cancellationToken: token), "decline test method attachment");
            await ProviderAsync(() => customers.UpdateAsync(customer.Id, new CustomerUpdateOptions
            {
                InvoiceSettings = new CustomerInvoiceSettingsOptions { DefaultPaymentMethod = decline.Id }
            }, cancellationToken: token), "decline test method selection");
            var pendingRequest = new StripeSubscriptionChangeSubmission(accountId, Guid.NewGuid(), customer.Id, original.Id,
                [new SubscriptionChangeItem(firstItem.Id, null, 2, false)]);
            var pending = await ProviderAsync(() => submitter.SubmitAsync(pendingRequest, token), "pending change submission");
            Assert.True(pending.HasPendingUpdate);
            Assert.True(pending.PendingMarkerMatches);
            Assert.NotNull(pending.PendingUpdateExpiresAt);
            Assert.True(pending.LatestInvoiceReported && pending.LatestInvoiceReference is not null);
            Assert.False(string.Equals(paid.LatestInvoiceReference, pending.LatestInvoiceReference, StringComparison.Ordinal),
                "The pending change did not produce a new invoice.");
            var pendingInvoice = await ProviderAsync(() => invoices.GetAsync(pending.LatestInvoiceReference!, cancellationToken: token), "pending invoice lookup");
            Assert.False(pendingInvoice.Livemode);
            Assert.Equal("open", pendingInvoice.Status);
            Assert.True(pendingInvoice.AmountDue > 0 && pendingInvoice.AttemptCount > 0 &&
                string.Equals(customer.Id, pendingInvoice.CustomerId, StringComparison.Ordinal));
            var changeInvoiceSource = new StripeSubscriptionChangeInvoiceSource(client);
            var openObservation = await ProviderAsync(() => changeInvoiceSource.GetAsync(customer.Id, original.Id, pendingInvoice.Id, token),
                "open correlated invoice observation");
            Assert.Equal("open", openObservation.Status);
            Assert.NotNull(openObservation.HostedUrl);
            Assert.Equal(Uri.UriSchemeHttps, openObservation.HostedUrl.Scheme);
            var beforePayment = await ProviderAsync(() => subscriptions.GetAsync(original.Id, cancellationToken: token), "pending subscription lookup");
            Assert.Equal(1, Assert.Single(beforePayment.Items.Data, item => string.Equals(item.Price.Id, firstPrice, StringComparison.Ordinal)).Quantity);

            var recoveredInvoice = await ProviderAsync(() => invoices.PayAsync(pending.LatestInvoiceReference!, new InvoicePayOptions
            {
                PaymentMethod = successful.Id
            }, cancellationToken: token), "pending invoice payment");
            Assert.False(recoveredInvoice.Livemode);
            Assert.Equal("paid", recoveredInvoice.Status);
            Assert.True(string.Equals(customer.Id, recoveredInvoice.CustomerId, StringComparison.Ordinal));
            var paidObservation = await ProviderAsync(() => changeInvoiceSource.GetAsync(customer.Id, original.Id, recoveredInvoice.Id, token),
                "paid correlated invoice observation");
            Assert.Equal("paid", paidObservation.Status);
            Assert.Null(paidObservation.HostedUrl);
            var recovered = await ProviderAsync(() => subscriptions.GetAsync(original.Id, cancellationToken: token), "recovered subscription lookup");
            Assert.False(recovered.Livemode);
            Assert.True(string.Equals(customer.Id, recovered.CustomerId, StringComparison.Ordinal));
            Assert.Null(recovered.PendingUpdate);
            Assert.Equal(2, Assert.Single(recovered.Items.Data, item => string.Equals(item.Price.Id, firstPrice, StringComparison.Ordinal)).Quantity);
            Assert.NotNull(recoveredInvoice.Lines);
            Assert.False(recoveredInvoice.Lines.HasMore);
            Assert.Equal(2, recoveredInvoice.Lines.Data.Count);
            foreach (var recoveredLine in recoveredInvoice.Lines.Data)
            {
                var data = recoveredLine.RawJsonElement!.Value;
                var details = data.GetProperty("parent").GetProperty("subscription_item_details");
                Assert.True(details.GetProperty("proration").GetBoolean());
                Assert.True(SameValue(firstItem.Id, details.GetProperty("subscription_item").GetString()), "Recovered line did not match the changed item.");
                Assert.True(SameValue(firstPrice, data.GetProperty("pricing").GetProperty("price_details").GetProperty("price").GetString()),
                    "Recovered line did not match the changed price.");
            }
            Assert.Contains(recoveredInvoice.Lines.Data, item => item.Amount < 0 && item.RawJsonElement!.Value.GetProperty("quantity_decimal").GetString() == "1");
            Assert.Contains(recoveredInvoice.Lines.Data, item => item.Amount > 0 && item.RawJsonElement!.Value.GetProperty("quantity_decimal").GetString() == "2");
            var recoveredObservation = await ProviderAsync(() => lineSource.GetAsync(customer.Id, original.Id, recoveredInvoice.Id, token), "recovered invoice-line observation");
            Assert.False(recoveredObservation.HasOtherLines);
            Assert.Equal(2, recoveredObservation.Lines.Count);
            Assert.All(recoveredObservation.Lines, item =>
            {
                Assert.True(SameValue(firstItem.Id, item.ItemReference), "Observed recovered item did not match.");
                Assert.True(SameValue(firstPrice, item.PriceReference), "Observed recovered price did not match.");
                Assert.True(item.IsProration);
            });
            Assert.Contains(recoveredObservation.Lines, item => item.Amount < 0 && item.Quantity == 1);
            Assert.Contains(recoveredObservation.Lines, item => item.Amount > 0 && item.Quantity == 2);
            Assert.True(recovered.Metadata.TryGetValue(StripeSubscriptionChangeSubmission.OperationMarkerKey, out var marker) &&
                string.Equals(pendingRequest.OperationMarker, marker, StringComparison.Ordinal));
            var pendingKey = StripeOperationHelpers.Request("subscription-change", accountId, pendingRequest.OperationId).IdempotencyKey;
            var recoveryEvents = await FindEventsAsync(events, eventStart,
                ["invoice.created", "invoice.paid", "customer.subscription.pending_update_applied"],
                items => items.Any(item => IsInvoice(item, "invoice.created", pendingInvoice.Id) && HasKey(item, pendingKey)) &&
                    items.Any(item => IsInvoice(item, "invoice.paid", pendingInvoice.Id)) &&
                    items.Any(item => IsSubscription(item, "customer.subscription.pending_update_applied", original.Id)), token);
            Assert.True(recoveryEvents.Any(item => IsInvoice(item, "invoice.created", pendingInvoice.Id) && HasKey(item, pendingKey)),
                "The synthetic pending invoice creation event did not report the submission key.");
            var pendingCreatedMatches = recoveryEvents.Where(item => IsInvoice(item, "invoice.created", pendingInvoice.Id) && HasKey(item, pendingKey)).ToArray();
            Assert.True(pendingCreatedMatches.Length == 1, "Expected one synthetic pending invoice-created event.");
            var pendingCreatedEvent = pendingCreatedMatches[0];
            var pendingEventInvoice = Assert.IsType<Invoice>(pendingCreatedEvent.Data.Object);
            Assert.False(pendingEventInvoice.Livemode);
            Assert.True(SameValue(customer.Id, pendingEventInvoice.CustomerId), "The pending invoice event customer did not match.");
            Assert.True(pendingEventInvoice.RawJsonElement is { ValueKind: JsonValueKind.Object });
            Assert.True(SameValue(original.Id, StripeInvoiceReader.ReadSubscriptionReference(pendingEventInvoice.RawJsonElement!.Value)),
                "The pending invoice event subscription did not match.");
            Assert.True(recoveryEvents.Any(item => IsInvoice(item, "invoice.paid", pendingInvoice.Id)), "The synthetic invoice-paid event was not found.");
            Assert.True(recoveryEvents.Any(item => IsSubscription(item, "customer.subscription.pending_update_applied", original.Id)),
                "The synthetic pending-update-applied event was not found.");
        }
        finally
        {
            if (customer is not null)
            {
                var deleted = await ProviderAsync(() => customers.DeleteAsync(customer.Id, cancellationToken: CancellationToken.None),
                    $"synthetic customer cleanup (probe {probeId:N})");
                Assert.True(deleted.Deleted, $"The synthetic sandbox customer for probe {probeId:N} was not deleted.");
            }
        }
    }

    private static bool SameValue(string? expected, string? actual) => string.Equals(expected, actual, StringComparison.Ordinal);

    private static string RequiredSetting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value && value == value.Trim()
        ? value : throw new InvalidOperationException($"The required sandbox setting {name} is missing or invalid.");

    private static async Task<IReadOnlyList<Event>> FindEventsAsync(EventService events, DateTime start, List<string> types,
        Func<IReadOnlyList<Event>, bool> found, CancellationToken cancellationToken)
    {
        IReadOnlyList<Event> result = [];
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var page = await ProviderAsync(() => events.ListAsync(new EventListOptions
            {
                Created = new DateRangeOptions { GreaterThanOrEqual = start }, Types = types, Limit = 100
            }, cancellationToken: cancellationToken), "sandbox event lookup");
            Assert.False(page.HasMore, "The bounded sandbox event page was incomplete.");
            result = page.Data;
            if (found(result))
                break;
            if (attempt < 9)
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        return result;
    }

    private static bool IsInvoice(Event item, string type, string reference) => !item.Livemode && item.Type == type &&
        item.Data.Object is Invoice invoice && string.Equals(invoice.Id, reference, StringComparison.Ordinal);

    private static bool IsSubscription(Event item, string type, string reference) => !item.Livemode && item.Type == type &&
        item.Data.Object is Subscription subscription && string.Equals(subscription.Id, reference, StringComparison.Ordinal);

    private static bool HasKey(Event item, string expected) => string.Equals(item.Request?.IdempotencyKey, expected, StringComparison.Ordinal);

    private static async Task<T> ProviderAsync<T>(Func<Task<T>> operation, string stage)
    {
        try
        {
            return await operation();
        }
        catch (Exception exception) when (exception is StripeException or HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            throw new InvalidOperationException($"Stripe sandbox test failed during {stage}; inspect the sandbox without exposing provider responses.");
        }
    }
}
