using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;
using Xunit;
using Portal = Stripe.BillingPortal;
using static Billing.IntegrationTests.Payments.StripeSandboxTestSupport;

namespace Billing.IntegrationTests.Payments;

/// <summary>Verifies the cancellation gateway using isolated Stripe test-mode resources.</summary>
[Collection("StripeSandbox")]
public sealed class StripeCancellationPortalSandboxTests
{
    /// <summary>Creates a restricted portal session without cancelling the synthetic subscription.</summary>
    [StripeSandboxFact]
    [Trait("Category", "StripeSandbox")]
    public async Task CreateSession_LeavesSubscriptionUnchanged()
    {
        var key = RequiredSetting("BILLING_STRIPE_SANDBOX_KEY");
        var price = RequiredSetting("BILLING_STRIPE_SANDBOX_PRICE_ONE");
        Assert.True(key.StartsWith("sk_test_", StringComparison.Ordinal) && key.Length > 8, "A full Stripe test-mode key is required.");
        Assert.True(price.StartsWith("price_", StringComparison.Ordinal), "A sandbox price reference is required.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var client = new StripeClient(key, httpClient: new SystemNetHttpClient(http, maxNetworkRetries: 0));
        var customers = new CustomerService(client);
        var methods = new PaymentMethodService(client);
        var subscriptions = new SubscriptionService(client);
        var configurations = new Portal.ConfigurationService(client);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var probeId = Guid.NewGuid();
        Customer? customer = null;

        try
        {
            customer = await ProviderAsync(() => customers.CreateAsync(new CustomerCreateOptions
            {
                Description = "Billing isolated cancellation portal sandbox test",
                Metadata = new Dictionary<string, string> { ["billing_sandbox_probe"] = probeId.ToString("N") }
            }, cancellationToken: token), $"customer creation (probe {probeId:N})");
            Assert.False(customer.Livemode);
            var method = await ProviderAsync(() => methods.CreateAsync(new PaymentMethodCreateOptions
            {
                Type = "card", Card = new PaymentMethodCardOptions { Token = "tok_visa" }
            }, cancellationToken: token), "test payment method creation");
            method = await ProviderAsync(() => methods.AttachAsync(method.Id,
                new PaymentMethodAttachOptions { Customer = customer.Id }, cancellationToken: token), "test payment method attachment");
            await ProviderAsync(() => customers.UpdateAsync(customer.Id, new CustomerUpdateOptions
            {
                InvoiceSettings = new CustomerInvoiceSettingsOptions { DefaultPaymentMethod = method.Id }
            }, cancellationToken: token), "customer payment method update");
            var subscription = await ProviderAsync(() => subscriptions.CreateAsync(new SubscriptionCreateOptions
            {
                Customer = customer.Id, PaymentBehavior = "error_if_incomplete",
                Items = [new SubscriptionItemOptions { Price = price, Quantity = 1 }]
            }, cancellationToken: token), "subscription creation");
            Assert.False(subscription.Livemode);
            Assert.Equal("active", subscription.Status);
            Assert.False(subscription.CancelAtPeriodEnd);

            Portal.Configuration? configuration = null;
            try
            {
                configuration = await ProviderAsync(() => configurations.CreateAsync(new Portal.ConfigurationCreateOptions
                {
                    Name = "Billing isolated cancellation portal sandbox test",
                    Metadata = new Dictionary<string, string> { ["billing_sandbox_probe"] = probeId.ToString("N") },
                    Features = new Portal.ConfigurationFeaturesOptions
                    {
                        SubscriptionCancel = new Portal.ConfigurationFeaturesSubscriptionCancelOptions
                        {
                            Enabled = true, Mode = "at_period_end", ProrationBehavior = "none"
                        }
                    }
                }, cancellationToken: token), $"portal configuration creation (probe {probeId:N})");
                Assert.False(configuration.Livemode);
                var gateway = new StripeCancellationPortalGateway(client);
                var accountId = Guid.NewGuid();
                var returnUrl = new Uri("https://example.test/billing");
                await Assert.ThrowsAsync<SubscriptionAccessException>(() => gateway.CreateAsync(accountId, Guid.NewGuid(), "cus_other",
                    subscription.Id, configuration.Id, returnUrl, token));
                var session = await ProviderAsync(() => gateway.CreateAsync(accountId, Guid.NewGuid(), customer.Id, subscription.Id,
                    configuration.Id, returnUrl, token), "cancellation portal session creation");
                Assert.True(session.Reference.StartsWith("bps_", StringComparison.Ordinal) && session.Url.Scheme == Uri.UriSchemeHttps,
                    "Stripe did not return a valid hosted portal session.");
                var after = await ProviderAsync(() => subscriptions.GetAsync(subscription.Id, cancellationToken: token), "subscription lookup");
                Assert.False(after.Livemode);
                Assert.Equal("active", after.Status);
                Assert.False(after.CancelAtPeriodEnd);
                Assert.Null(after.CancelAt);
                Assert.Null(after.CanceledAt);
            }
            finally
            {
                if (configuration is not null)
                {
                    var archived = await ProviderAsync(() => configurations.UpdateAsync(configuration.Id,
                        new Portal.ConfigurationUpdateOptions { Active = false }, cancellationToken: CancellationToken.None),
                        $"portal configuration cleanup (probe {probeId:N})");
                    Assert.False(archived.Active, $"The synthetic portal configuration for probe {probeId:N} remains active.");
                }
            }
        }
        finally
        {
            if (customer is not null)
            {
                var deleted = await ProviderAsync(() => customers.DeleteAsync(customer.Id, cancellationToken: CancellationToken.None),
                    $"synthetic customer cleanup (probe {probeId:N})");
                Assert.True(deleted.Deleted, $"The synthetic customer for probe {probeId:N} was not deleted.");
            }
        }
    }

}
