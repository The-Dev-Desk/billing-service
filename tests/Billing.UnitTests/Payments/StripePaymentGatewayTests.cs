using System.Net;
using System.Text;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Stripe;

namespace Billing.UnitTests.Payments;

/// <summary>Checks Stripe request mapping without contacting Stripe.</summary>
public sealed class StripePaymentGatewayTests
{
    /// <summary>Creates a customer with account metadata and a stable operation key.</summary>
    [Fact]
    public async Task CreateCustomer_MapsAccountAndIdempotency()
    {
        using var handler = new RecordingHandler("{\"id\":\"cus_test_1\",\"object\":\"customer\"}");
        var gateway = Gateway(handler);
        var accountId = Guid.NewGuid();
        var operationId = Guid.NewGuid();

        var customer = await gateway.CreateCustomerAsync(accountId, operationId, CancellationToken.None);

        Assert.Equal("cus_test_1", customer);
        Assert.Equal("/v1/customers", handler.Path);
        Assert.Equal($"billing:customer:{accountId:N}:{operationId:N}", handler.IdempotencyKey);
        Assert.Contains($"metadata[billing_account_id]={accountId:D}", handler.Body);
        Assert.Contains($"metadata[billing_operation_id]={operationId:D}", handler.Body);
    }

    /// <summary>Creates a recurring checkout with the resolved customer, prices, and account metadata.</summary>
    [Fact]
    public async Task CreateCheckout_MapsSubscriptionAndItems()
    {
        using var handler = new RecordingHandler("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"url\":\"https://checkout.stripe.com/c/pay/test\"}");
        var gateway = Gateway(handler);
        var accountId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var request = new CheckoutRequest(accountId, operationId, "cus_test_1",
            [new CheckoutLine("price_reports", 2), new CheckoutLine("price_dashboard", 3)],
            new Uri("https://app.example.test/success?session_id={CHECKOUT_SESSION_ID}"), new Uri("https://app.example.test/cancel"));

        var session = await gateway.CreateCheckoutAsync(request, CancellationToken.None);

        Assert.Equal("cs_test_1", session.Reference);
        Assert.Equal("https://checkout.stripe.com/c/pay/test", session.Url.AbsoluteUri);
        Assert.Equal("/v1/checkout/sessions", handler.Path);
        Assert.Equal($"billing:checkout:{accountId:N}:{operationId:N}", handler.IdempotencyKey);
        Assert.Contains("mode=subscription", handler.Body);
        Assert.Contains("customer=cus_test_1", handler.Body);
        Assert.Contains($"client_reference_id={accountId:D}", handler.Body);
        Assert.Contains($"subscription_data[metadata][billing_account_id]={accountId:D}", handler.Body);
        Assert.Contains($"subscription_data[metadata][billing_operation_id]={operationId:D}", handler.Body);
        Assert.Contains("success_url=https://app.example.test/success?session_id={CHECKOUT_SESSION_ID}", handler.Body);
        Assert.Contains("line_items[0][price]=price_reports", handler.Body);
        Assert.Contains("line_items[0][quantity]=2", handler.Body);
        Assert.Contains("line_items[1][price]=price_dashboard", handler.Body);
        Assert.Contains("line_items[1][quantity]=3", handler.Body);
    }

    /// <summary>Uses the explicitly reviewed portal configuration and an idempotency key.</summary>
    [Fact]
    public async Task CreatePortal_UsesExplicitConfiguration()
    {
        using var handler = new RecordingHandler("{\"id\":\"bps_test_1\",\"object\":\"billing_portal.session\",\"url\":\"https://billing.stripe.com/p/session/test\"}");
        var gateway = Gateway(handler);
        var accountId = Guid.NewGuid();
        var operationId = Guid.NewGuid();

        var session = await gateway.CreatePortalAsync(accountId, operationId, "cus_test_1", "bpc_test_1",
            new Uri("https://app.example.test/billing"), CancellationToken.None);

        Assert.Equal("bps_test_1", session.Reference);
        Assert.Equal("/v1/billing_portal/sessions", handler.Path);
        Assert.Equal($"billing:portal:{accountId:N}:{operationId:N}", handler.IdempotencyKey);
        Assert.Contains("configuration=bpc_test_1", handler.Body);
        Assert.Contains("customer=cus_test_1", handler.Body);
        Assert.Contains("flow_data[type]=payment_method_update", handler.Body);
        Assert.Contains("flow_data[after_completion][type]=redirect", handler.Body);
        Assert.Contains("flow_data[after_completion][redirect][return_url]=https://app.example.test/billing", handler.Body);
    }

    /// <summary>Bounds provider calls and response-body reads for hosted-session creation and Checkout reads.</summary>
    [Fact]
    public async Task HostedSessionOperations_TimeoutIncludesResponseBody()
    {
        using var customer = new BlockingHandler();
        using var checkout = new BlockingBodyHandler();
        using var portal = new BlockingBodyHandler();
        using var status = new BlockingBodyHandler();
        using var replacement = new BlockingBodyHandler();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var operations = CreateBlockedOperations(customer, checkout, portal, status, replacement, CancellationToken.None);
        await Task.WhenAll(customer.Started.Task, checkout.ReadStarted.Task, portal.ReadStarted.Task, status.ReadStarted.Task,
            replacement.ReadStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));

        await Task.WhenAll(operations.Select(operation => Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation)))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(18), TimeSpan.FromSeconds(35));
    }

    /// <summary>Propagates caller cancellation for each in-flight provider request.</summary>
    [Fact]
    public async Task HostedSessionOperations_PropagateCallerCancellation()
    {
        using var customer = new BlockingHandler();
        using var checkout = new BlockingBodyHandler();
        using var portal = new BlockingBodyHandler();
        using var status = new BlockingBodyHandler();
        using var replacement = new BlockingBodyHandler();
        using var cancellation = new CancellationTokenSource();
        var operations = CreateBlockedOperations(customer, checkout, portal, status, replacement, cancellation.Token);
        await Task.WhenAll(customer.Started.Task, checkout.ReadStarted.Task, portal.ReadStarted.Task, status.ReadStarted.Task,
            replacement.ReadStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));

        cancellation.Cancel();

        await Task.WhenAll(operations.Select(operation => Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation)))
            .WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>Creates a restricted cancellation flow only after validating ownership and portal policy.</summary>
    [Fact]
    public async Task CreateCancellationPortal_UsesOwnedSubscriptionAndReviewedConfiguration()
    {
        using var handler = new RecordingHandler(CancellationSubscription(), CancellationConfiguration(),
            "{\"id\":\"bps_test_1\",\"object\":\"billing_portal.session\",\"url\":\"https://billing.stripe.com/p/session/test\"}");
        var account = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = await CancellationGateway(handler).CreateAsync(account, operation, "cus_test_1", "sub_test_1", "bpc_test_1",
            new Uri("https://app.example.test/billing"), CancellationToken.None);
        Assert.Equal("bps_test_1", session.Reference);
        Assert.Equal(new[] { "/v1/subscriptions/sub_test_1", "/v1/billing_portal/configurations/bpc_test_1", "/v1/billing_portal/sessions" }, handler.Paths);
        Assert.Equal($"billing:cancellation:{account:N}:{operation:N}", handler.IdempotencyKey);
        Assert.Contains("customer=cus_test_1", handler.Body);
        Assert.Contains("configuration=bpc_test_1", handler.Body);
        Assert.Contains("flow_data[type]=subscription_cancel", handler.Body);
        Assert.Contains("flow_data[subscription_cancel][subscription]=sub_test_1", handler.Body);
        Assert.Contains("flow_data[after_completion][type]=redirect", handler.Body);
        Assert.Contains("flow_data[after_completion][redirect][return_url]=https://app.example.test/billing", handler.Body);
    }

    /// <summary>Rejects a subscription belonging to another customer before creating a portal session.</summary>
    [Fact]
    public async Task CreateCancellationPortal_RejectsForeignSubscription()
    {
        using var handler = new RecordingHandler(CancellationSubscription().Replace("cus_test_1", "cus_foreign", StringComparison.Ordinal));
        await Assert.ThrowsAsync<SubscriptionAccessException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Equal(new[] { "/v1/subscriptions/sub_test_1" }, handler.Paths);
    }

    /// <summary>Maps a missing subscription to the same inaccessible outcome as another customer's subscription.</summary>
    [Fact]
    public async Task CreateCancellationPortal_RejectsMissingSubscription()
    {
        using var handler = new RecordingHandler("{\"error\":{\"type\":\"invalid_request_error\",\"code\":\"resource_missing\",\"message\":\"No such subscription\"}}")
        {
            StatusCode = HttpStatusCode.NotFound
        };
        await Assert.ThrowsAsync<SubscriptionAccessException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Cancels an in-flight cancellation lookup when the caller disconnects.</summary>
    [Fact]
    public async Task CreateCancellationPortal_PropagatesCallerCancellation()
    {
        using var handler = new BlockingHandler();
        using var cancellation = new CancellationTokenSource();
        var operation = CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(), "cus_test_1", "sub_test_1", "bpc_test_1",
            new Uri("https://app.example.test/billing"), cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    /// <summary>Rejects live-mode, incomplete, or mismatched subscription responses.</summary>
    /// <param name="original">The valid JSON fragment to replace.</param>
    /// <param name="replacement">The invalid JSON fragment.</param>
    [Theory]
    [InlineData("\"id\":\"sub_test_1\"", "\"id\":\"sub_other\"")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"status\":\"active\"", "\"status\":\"unknown\"")]
    public async Task CreateCancellationPortal_RejectsInvalidSubscription(string original, string replacement)
    {
        using var handler = new RecordingHandler(CancellationSubscription().Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects a portal configuration that does not enforce the reviewed cancellation policy.</summary>
    /// <param name="original">The valid JSON fragment to replace.</param>
    /// <param name="replacement">The invalid JSON fragment.</param>
    [Theory]
    [InlineData("\"id\":\"bpc_test_1\"", "\"id\":\"bpc_other\"")]
    [InlineData("\"active\":true", "\"active\":false")]
    [InlineData("\"active\":true,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"enabled\":true", "\"enabled\":false")]
    [InlineData("\"enabled\":true,", "")]
    [InlineData("\"mode\":\"at_period_end\"", "\"mode\":\"immediately\"")]
    [InlineData("\"proration_behavior\":\"none\"", "\"proration_behavior\":\"create_prorations\"")]
    public async Task CreateCancellationPortal_RejectsUnsafeConfiguration(string original, string replacement)
    {
        using var handler = new RecordingHandler(CancellationSubscription(), CancellationConfiguration().Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<CancellationPortalConfigurationException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Equal(2, handler.Paths.Count);
    }

    /// <summary>Rejects provider responses that cannot be deserialized as a valid portal configuration.</summary>
    /// <param name="original">The valid JSON fragment to replace.</param>
    /// <param name="replacement">The malformed JSON fragment.</param>
    [Theory]
    [InlineData("\"active\":true", "\"active\":\"true\"")]
    [InlineData("\"enabled\":true", "\"enabled\":\"true\"")]
    public async Task CreateCancellationPortal_RejectsMalformedConfiguration(string original, string replacement)
    {
        using var handler = new RecordingHandler(CancellationSubscription(), CancellationConfiguration().Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<StripeException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Equal(2, handler.Paths.Count);
    }

    /// <summary>Rejects canceled subscriptions without creating a portal session.</summary>
    /// <param name="status">The terminal Stripe subscription status.</param>
    [Theory]
    [InlineData("canceled")]
    [InlineData("incomplete_expired")]
    public async Task CreateCancellationPortal_RejectsTerminalSubscription(string status)
    {
        using var handler = new RecordingHandler(CancellationSubscription().Replace("\"active\"", $"\"{status}\"", StringComparison.Ordinal));
        await Assert.ThrowsAsync<SubscriptionCancellationUnavailableException>(() => CancellationGateway(handler).CreateAsync(Guid.NewGuid(), Guid.NewGuid(),
            "cus_test_1", "sub_test_1", "bpc_test_1", new Uri("https://app.example.test/billing"), CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    private static string CancellationSubscription() =>
        "{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"active\"}";

    private static string CancellationConfiguration() =>
        "{\"id\":\"bpc_test_1\",\"object\":\"billing_portal.configuration\",\"active\":true,\"livemode\":false,\"features\":{\"subscription_cancel\":{\"enabled\":true,\"mode\":\"at_period_end\",\"proration_behavior\":\"none\"}}}";

    /// <summary>Rejects invalid input without sending a provider request.</summary>
    [Fact]
    public async Task CreateCheckout_RejectsInvalidInput()
    {
        using var handler = new RecordingHandler("{}");
        var gateway = Gateway(handler);
        var accountId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var secure = new Uri("https://app.example.test/return");
        var request = new CheckoutRequest(accountId, operationId, "cus_test_1", [new CheckoutLine("price_1", 1)], secure, secure);

        await Assert.ThrowsAsync<ArgumentException>(() => gateway.CreateCheckoutAsync(request with { CustomerReference = " " }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.CreateCheckoutAsync(request with { Items = [new CheckoutLine("price_1", 0)] }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.CreateCheckoutAsync(request with { SuccessUrl = new Uri("http://app.example.test/") }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => gateway.CreatePortalAsync(accountId, operationId, "cus_test_1", "", secure, CancellationToken.None));
        Assert.Null(handler.Path);
    }

    /// <summary>Accepts compatible active test-mode recurring licensed prices.</summary>
    [Fact]
    public async Task ValidateCheckoutPrices_AcceptsCompatibleLicensedPrices()
    {
        using var handler = new RecordingHandler(PriceResponse("price_one"), PriceResponse("price_two"));
        await CheckoutPriceValidator(handler).ValidateAsync(["price_one", "price_two"], CancellationToken.None);
        Assert.Equal(new[] { "/v1/prices/price_one", "/v1/prices/price_two" }, handler.Paths);
    }

    /// <summary>Reports a missing configured price as a Checkout configuration failure.</summary>
    [Fact]
    public async Task ValidateCheckoutPrices_RejectsMissingPrice()
    {
        using var handler = new RecordingHandler("{\"error\":{\"type\":\"invalid_request_error\",\"code\":\"resource_missing\",\"message\":\"No such price\"}}")
        {
            StatusCode = HttpStatusCode.NotFound
        };
        await Assert.ThrowsAsync<CheckoutPriceConfigurationException>(() => CheckoutPriceValidator(handler).ValidateAsync(["price_one"], CancellationToken.None));
    }

    /// <summary>Rejects unsafe or incomplete Stripe price responses.</summary>
    /// <param name="original">The valid JSON fragment to replace.</param>
    /// <param name="replacement">The invalid JSON fragment.</param>
    [Theory]
    [InlineData("\"id\":\"price_one\"", "\"id\":\"price_other\"")]
    [InlineData("\"active\":true", "\"active\":false")]
    [InlineData("\"active\":true,", "")]
    [InlineData("\"livemode\":false", "\"livemode\":true")]
    [InlineData("\"livemode\":false,", "")]
    [InlineData("\"type\":\"recurring\"", "\"type\":\"one_time\"")]
    [InlineData("\"usage_type\":\"licensed\"", "\"usage_type\":\"metered\"")]
    [InlineData("\"interval\":\"month\"", "\"interval\":\"invalid\"")]
    [InlineData("\"interval_count\":1", "\"interval_count\":0")]
    [InlineData("\"transform_quantity\":null,", "")]
    [InlineData("\"transform_quantity\":null", "\"transform_quantity\":{\"divide_by\":5,\"round\":\"up\"}")]
    public async Task ValidateCheckoutPrices_RejectsUnsafePrice(string original, string replacement)
    {
        var response = PriceResponse("price_one").Replace(original, replacement, StringComparison.Ordinal);
        using var handler = new RecordingHandler(response);
        await Assert.ThrowsAsync<CheckoutPriceConfigurationException>(() => CheckoutPriceValidator(handler).ValidateAsync(["price_one"], CancellationToken.None));
    }

    /// <summary>Rejects prices that cannot share the same currency and recurring interval.</summary>
    /// <param name="original">The compatible JSON fragment to replace.</param>
    /// <param name="replacement">The incompatible JSON fragment.</param>
    [Theory]
    [InlineData("\"currency\":\"usd\"", "\"currency\":\"eur\"")]
    [InlineData("\"interval\":\"month\"", "\"interval\":\"year\"")]
    [InlineData("\"interval_count\":1", "\"interval_count\":3")]
    public async Task ValidateCheckoutPrices_RejectsIncompatiblePrices(string original, string replacement)
    {
        using var handler = new RecordingHandler(PriceResponse("price_one"), PriceResponse("price_two").Replace(original, replacement, StringComparison.Ordinal));
        await Assert.ThrowsAsync<CheckoutPriceConfigurationException>(() => CheckoutPriceValidator(handler).ValidateAsync(["price_one", "price_two"], CancellationToken.None));
    }

    private static string PriceResponse(string reference) => $$$"""
        {"id":"{{{reference}}}","object":"price","active":true,"livemode":false,"type":"recurring",
        "currency":"usd","transform_quantity":null,"recurring":{"interval":"month","interval_count":1,"usage_type":"licensed"}}
        """;

    /// <summary>Maps invoice amounts and hosted URL from the correct customer and forwards pagination.</summary>
    [Fact]
    public async Task ListInvoices_MapsInvoicePage()
    {
        using var handler = new RecordingHandler("""
            {"object":"list","has_more":true,"data":[{"id":"in_test_1","object":"invoice","customer":"cus_test_1","livemode":false,
            "number":"INV-1","status":"open","currency":"usd","amount_due":1200,"amount_paid":100,
            "created":1700000000,"hosted_invoice_url":"https://invoice.stripe.com/i/test"}]}
            """);
        var page = await InvoiceReader(handler).ListAsync("cus_test_1", "in_prior", CancellationToken.None);
        Assert.Equal("/v1/invoices", handler.Path);
        Assert.Contains("customer=cus_test_1", handler.Query);
        Assert.Contains("limit=25", handler.Query);
        Assert.Contains("starting_after=in_prior", handler.Query);
        var invoice = Assert.Single(page.Invoices);
        Assert.Equal("in_test_1", invoice.Reference);
        Assert.Equal("INV-1", invoice.Number);
        Assert.Equal("open", invoice.Status);
        Assert.Equal("usd", invoice.Currency);
        Assert.Equal(1200, invoice.AmountDue);
        Assert.Equal(100, invoice.AmountPaid);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), invoice.CreatedAt);
        Assert.Equal(new Uri("https://invoice.stripe.com/i/test"), invoice.HostedUrl);
        Assert.Equal("in_test_1", page.NextCursor);
    }

    /// <summary>Maps subscription invoice parents on the supported invoice reader.</summary>
    /// <param name="parent">The provider parent JSON value.</param>
    /// <param name="expected">The expected subscription reference, when supplied.</param>
    [Theory]
    [InlineData("null", null)]
    [InlineData("{\"type\":\"subscription_details\",\"subscription_details\":{\"subscription\":\"sub_test_1\"}}", "sub_test_1")]
    [InlineData("{\"type\":\"subscription_details\",\"subscription_details\":{\"subscription\":{\"id\":\"sub_test_1\",\"object\":\"subscription\"}}}", "sub_test_1")]
    [InlineData("{\"type\":\"quote_details\",\"quote_details\":{\"quote\":\"qt_test_1\"}}", null)]
    public async Task ListInvoices_MapsParent(string parent, string? expected)
    {
        using var handler = new RecordingHandler($$"""
            {"object":"list","has_more":false,"data":[{"id":"in_test_1","object":"invoice","customer":"cus_test_1","status":"paid","currency":"usd",
            "livemode":false,"amount_due":1200,"amount_paid":1200,"created":1700000000,"parent":{{parent}}}]}
            """);
        var page = await InvoiceReader(handler).ListAsync("cus_test_1", null, CancellationToken.None);
        Assert.Equal(expected, Assert.Single(page.Invoices).SubscriptionReference);
    }

    /// <summary>Rejects unsupported or incomplete invoice parent associations.</summary>
    /// <param name="parent">The invalid provider parent JSON value.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":\"unknown\"}")]
    [InlineData("{\"type\":\"quote_details\"}")]
    [InlineData("{\"type\":\"subscription_details\",\"subscription_details\":{}}")]
    [InlineData("{\"type\":\"subscription_details\",\"subscription_details\":{\"subscription\":\"sub_bad/value\"}}")]
    public async Task ListInvoices_RejectsInvalidParent(string parent)
    {
        using var handler = new RecordingHandler($$"""
            {"object":"list","has_more":false,"data":[{"id":"in_test_1","object":"invoice","customer":"cus_test_1","status":"paid","currency":"usd",
            "livemode":false,"amount_due":1200,"amount_paid":1200,"created":1700000000,"parent":{{parent}}}]}
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvoiceReader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects invoice pages with inconsistent customers, missing financial fields, or unsafe hosted URLs.</summary>
    [Theory]
    [InlineData("{\"object\":\"list\",\"has_more\":true,\"data\":[]}")]
    [InlineData("{\"object\":\"list\",\"data\":[{\"id\":\"in_1\",\"object\":\"invoice\",\"customer\":\"cus_other\"}]}")]
    [InlineData("{\"object\":\"list\",\"data\":[{\"id\":\"in_1\",\"object\":\"invoice\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"open\",\"currency\":\"usd\"}]}")]
    [InlineData("{\"object\":\"list\",\"data\":[{\"id\":\"in_1\",\"object\":\"invoice\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"open\",\"currency\":\"usd\",\"amount_due\":0,\"amount_paid\":0,\"created\":1700000000,\"hosted_invoice_url\":\"http://example.test/\"}]}")]
    public async Task ListInvoices_RejectsInconsistentProviderPages(string response)
    {
        using var handler = new RecordingHandler(response);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvoiceReader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects invoices that are live-mode or do not explicitly identify their mode.</summary>
    /// <param name="mode">The raw provider mode field.</param>
    /// <param name="exceptionType">The expected provider or validation error type.</param>
    [Theory]
    [InlineData("", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":true", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":null", typeof(StripeException))]
    public async Task ListInvoices_RejectsUnsafeMode(string mode, Type exceptionType)
    {
        using var handler = new RecordingHandler($$$"""
            {"object":"list","has_more":false,"data":[{"id":"in_1","object":"invoice","customer":"cus_test_1"{{{mode}}},
            "status":"open","currency":"usd","amount_due":0,"amount_paid":0,"created":1700000000}]}
            """);
        await Assert.ThrowsAsync(exceptionType, () => InvoiceReader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects an otherwise valid invoice page when Stripe omits its pagination flag.</summary>
    [Fact]
    public async Task ListInvoices_RejectsMissingPaginationFlag()
    {
        using var handler = new RecordingHandler("""
            {"object":"list","data":[{"id":"in_1","object":"invoice","customer":"cus_test_1","livemode":false,"status":"open",
            "currency":"usd","amount_due":0,"amount_paid":0,"created":1700000000}]}
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvoiceReader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects malformed invoice cursors before contacting Stripe.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("in_")]
    [InlineData("sub_test_1")]
    [InlineData("in_bad/value")]
    public async Task ListInvoices_RejectsMalformedCursor(string cursor)
    {
        using var handler = new RecordingHandler("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => InvoiceReader(handler).ListAsync("cus_test_1", cursor, CancellationToken.None));
        Assert.Null(handler.Path);
    }

    /// <summary>Does not return a success-shaped result for an invalid provider response.</summary>
    [Fact]
    public async Task CreateCheckout_RejectsMissingSessionUrl()
    {
        using var handler = new RecordingHandler("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\"}");
        var gateway = Gateway(handler);
        var secure = new Uri("https://app.example.test/return");
        var request = new CheckoutRequest(Guid.NewGuid(), Guid.NewGuid(), "cus_test_1", [new CheckoutLine("price_1", 1)], secure, secure);

        await Assert.ThrowsAsync<InvalidOperationException>(() => gateway.CreateCheckoutAsync(request, CancellationToken.None));
    }

    /// <summary>Reads all subscription statuses for one customer and reports both pagination boundaries.</summary>
    [Fact]
    public async Task ListSubscriptions_MapsCustomerAndPage()
    {
        using var handler = new RecordingHandler("""
            {"object":"list","has_more":true,"data":[{"id":"sub_test_1","object":"subscription","customer":"cus_test_1","livemode":false,
            "status":"active","cancel_at_period_end":true,"items":{"object":"list","has_more":true,"data":[
            {"id":"si_test_1","object":"subscription_item","price":{"id":"price_reports","object":"price"},"quantity":5,
            "current_period_start":1700000000,"current_period_end":1702592000}]}}]}
            """);
        var reader = Reader(handler);

        var page = await reader.ListAsync("cus_test_1", "sub_prior", CancellationToken.None);

        Assert.Equal("/v1/subscriptions", handler.Path);
        Assert.Contains("customer=cus_test_1", handler.Query);
        Assert.Contains("status=all", handler.Query);
        Assert.Contains("limit=25", handler.Query);
        Assert.Contains("starting_after=sub_prior", handler.Query);
        var subscription = Assert.Single(page.Subscriptions);
        Assert.Equal("sub_test_1", subscription.Reference);
        Assert.Equal("active", subscription.Status);
        Assert.True(subscription.CancelAtPeriodEnd);
        Assert.True(subscription.ItemsHaveMore);
        Assert.Equal(new SubscriptionItemView("si_test_1", "price_reports", 5,
            DateTimeOffset.FromUnixTimeSeconds(1700000000), DateTimeOffset.FromUnixTimeSeconds(1702592000)), Assert.Single(subscription.Items));
        Assert.Equal("sub_test_1", page.NextCursor);
    }

    /// <summary>Refuses provider responses for another customer or with incomplete pagination.</summary>
    [Theory]
    [InlineData("{\"object\":\"list\",\"has_more\":true,\"data\":[]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":false,\"data\":[{\"id\":\"sub_1\",\"object\":\"subscription\",\"customer\":\"cus_other\"}]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":false,\"data\":[{\"id\":\"sub_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"status\":\"active\"}]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":false,\"data\":[{\"id\":\"sub_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"active\",\"items\":{\"object\":\"list\",\"data\":[{\"id\":\"si_1\",\"object\":\"subscription_item\"}]}}]}")]
    [InlineData("{\"object\":\"list\",\"has_more\":false,\"data\":[{\"id\":\"sub_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false,\"status\":\"active\",\"items\":{\"object\":\"list\",\"data\":[{\"id\":\"si_1\",\"object\":\"subscription_item\",\"price\":{\"id\":\"price_1\",\"object\":\"price\"},\"quantity\":-1}]}}]}")]
    public async Task ListSubscriptions_RejectsInconsistentProviderPages(string response)
    {
        using var handler = new RecordingHandler(response);
        var reader = Reader(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects missing cancellation and pagination flags rather than treating them as false.</summary>
    [Theory]
    [InlineData("", ",\"has_more\":false", ",\"has_more\":false")]
    [InlineData(",\"cancel_at_period_end\":false", "", ",\"has_more\":false")]
    [InlineData(",\"cancel_at_period_end\":false", ",\"has_more\":false", "")]
    public async Task ListSubscriptions_RejectsMissingFlags(string cancelFlag, string itemFlag, string pageFlag)
    {
        using var handler = new RecordingHandler($$$"""
            {"object":"list"{{{pageFlag}}},"data":[{"id":"sub_test_1","object":"subscription","customer":"cus_test_1","livemode":false,
            "status":"active"{{{cancelFlag}}},"items":{"object":"list"{{{itemFlag}}},"data":[]}}]}
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects subscriptions that are live-mode or do not explicitly identify their mode.</summary>
    /// <param name="mode">The raw provider mode field.</param>
    /// <param name="exceptionType">The expected provider or validation error type.</param>
    [Theory]
    [InlineData("", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":true", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":null", typeof(StripeException))]
    public async Task ListSubscriptions_RejectsUnsafeMode(string mode, Type exceptionType)
    {
        using var handler = new RecordingHandler($$$"""
            {"object":"list","has_more":false,"data":[{"id":"sub_test_1","object":"subscription","customer":"cus_test_1"{{{mode}}},
            "status":"active","cancel_at_period_end":false,"items":{"object":"list","has_more":false,"data":[]}}]}
            """);
        await Assert.ThrowsAsync(exceptionType, () => Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None));
    }

    /// <summary>Distinguishes omitted and zero quantities and omits the final page cursor.</summary>
    [Theory]
    [InlineData("", null)]
    [InlineData(",\"quantity\":0", 0L)]
    public async Task ListSubscriptions_PreservesUnspecifiedQuantity(string quantityJson, long? expectedQuantity)
    {
        using var handler = new RecordingHandler($$$"""
            {"object":"list","has_more":false,"data":[{"id":"sub_test_1","object":"subscription","customer":"cus_test_1","livemode":false,
            "status":"active","cancel_at_period_end":false,"items":{"object":"list","has_more":false,"data":[
            {"id":"si_test_1","object":"subscription_item","price":{"id":"price_metered","object":"price"}{{{quantityJson}}}}]}}]}
            """);
        var page = await Reader(handler).ListAsync("cus_test_1", null, CancellationToken.None);
        var subscription = Assert.Single(page.Subscriptions);
        Assert.False(subscription.ItemsHaveMore);
        Assert.Equal(expectedQuantity, Assert.Single(subscription.Items).Quantity);
        Assert.Null(page.NextCursor);
    }

    /// <summary>Rejects malformed cursors before sending a provider request.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("sub_")]
    [InlineData("cus_test_1")]
    [InlineData("sub_bad/value")]
    public async Task ListSubscriptions_RejectsMalformedCursor(string cursor)
    {
        using var handler = new RecordingHandler("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => Reader(handler).ListAsync("cus_test_1", cursor, CancellationToken.None));
        Assert.Null(handler.Path);
    }

    /// <summary>Checks subscription ownership before reading a paginated subscription-item list.</summary>
    [Fact]
    public async Task ListSubscriptionItems_ValidatesOwnershipAndMapsPage()
    {
        using var handler = new RecordingHandler(
            "{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false}",
            "{\"object\":\"list\",\"has_more\":true,\"data\":[{\"id\":\"si_test_2\",\"object\":\"subscription_item\",\"subscription\":\"sub_test_1\",\"price\":{\"id\":\"price_1\",\"object\":\"price\"},\"quantity\":2}]}");
        var page = await Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", "si_prior", CancellationToken.None);
        Assert.Equal(new[] { "/v1/subscriptions/sub_test_1", "/v1/subscription_items" }, handler.Paths);
        Assert.Contains("subscription=sub_test_1", handler.Query);
        Assert.Contains("starting_after=si_prior", handler.Query);
        Assert.Contains("limit=25", handler.Query);
        Assert.Equal(new SubscriptionItemView("si_test_2", "price_1", 2, null, null), Assert.Single(page.Items));
        Assert.Equal("si_test_2", page.NextCursor);
        Assert.Null(page.HasPendingUpdate);
    }

    /// <summary>Preserves unknown, absent, and pending update states from subscription responses.</summary>
    /// <param name="field">The provider pending-update field.</param>
    /// <param name="pending">The expected pending-update state.</param>
    /// <param name="expires">The expected expiry in Unix seconds, if any.</param>
    [Theory]
    [InlineData("", null, null)]
    [InlineData(",\"pending_update\":null", false, null)]
    [InlineData(",\"pending_update\":{\"expires_at\":1700000000}", true, 1700000000L)]
    public async Task ListSubscriptionItems_PreservesPendingUpdate(string field, bool? pending, long? expires)
    {
        using var handler = new RecordingHandler(
            $"{{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false{field}}}",
            "{\"object\":\"list\",\"has_more\":false,\"data\":[]}");
        var page = await Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None);
        Assert.Equal(pending, page.HasPendingUpdate);
        Assert.Equal(expires, page.PendingUpdateExpiresAt?.ToUnixTimeSeconds());
    }

    /// <summary>Rejects a pending update without an explicit valid expiration.</summary>
    [Fact]
    public async Task ListSubscriptionItems_RejectsMissingPendingUpdateExpiration()
    {
        using var handler = new RecordingHandler("{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false,\"pending_update\":{}}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Does not query items when the parent subscription is live-mode or mode-ambiguous.</summary>
    /// <param name="mode">The raw provider mode field.</param>
    /// <param name="exceptionType">The expected provider or validation error type.</param>
    [Theory]
    [InlineData("", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":true", typeof(InvalidOperationException))]
    [InlineData(",\"livemode\":null", typeof(StripeException))]
    public async Task ListSubscriptionItems_RejectsUnsafeSubscriptionMode(string mode, Type exceptionType)
    {
        using var handler = new RecordingHandler($$$"""
            {"id":"sub_test_1","object":"subscription","customer":"cus_test_1"{{{mode}}}}
            """);
        await Assert.ThrowsAsync(exceptionType, () => Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Does not query items for a subscription owned by another customer.</summary>
    [Fact]
    public async Task ListSubscriptionItems_RejectsAnotherCustomer()
    {
        using var handler = new RecordingHandler("{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_other\"}");
        await Assert.ThrowsAsync<SubscriptionAccessException>(() => Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None));
        Assert.Single(handler.Paths);
    }

    /// <summary>Rejects items that Stripe associates with a different subscription.</summary>
    [Fact]
    public async Task ListSubscriptionItems_RejectsMismatchedItems()
    {
        using var handler = new RecordingHandler(
            "{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false}",
            "{\"object\":\"list\",\"data\":[{\"id\":\"si_1\",\"object\":\"subscription_item\",\"subscription\":\"sub_other\"}]}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None));
    }

    /// <summary>Rejects a provider item whose billing period ends before it starts.</summary>
    [Fact]
    public async Task ListSubscriptionItems_RejectsReversedBillingPeriod()
    {
        using var handler = new RecordingHandler(
            "{\"id\":\"sub_test_1\",\"object\":\"subscription\",\"customer\":\"cus_test_1\",\"livemode\":false}",
            "{\"object\":\"list\",\"has_more\":false,\"data\":[{\"id\":\"si_1\",\"object\":\"subscription_item\",\"subscription\":\"sub_test_1\",\"price\":{\"id\":\"price_1\",\"object\":\"price\"},\"current_period_start\":1700000001,\"current_period_end\":1700000000}]}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reader(handler).ListItemsAsync("cus_test_1", "sub_test_1", null, CancellationToken.None));
    }

    /// <summary>Hides missing subscriptions without concealing other provider errors.</summary>
    [Fact]
    public async Task ListSubscriptionItems_MapsMissingSubscription()
    {
        using var handler = new RecordingHandler("{\"error\":{\"type\":\"invalid_request_error\",\"code\":\"resource_missing\",\"message\":\"No such subscription\"}}")
        {
            StatusCode = HttpStatusCode.NotFound
        };
        await Assert.ThrowsAsync<SubscriptionAccessException>(() => Reader(handler).ListItemsAsync("cus_test_1", "sub_missing", null, CancellationToken.None));
    }

    /// <summary>Reads the current status of the payer's test-mode Checkout session.</summary>
    [Fact]
    public async Task GetCheckoutStatus_MapsCurrentSession()
    {
        using var handler = new RecordingHandler("""
            {"id":"cs_test_1","object":"checkout.session","customer":"cus_test_1","livemode":false,
            "mode":"subscription","status":"complete","payment_status":"paid","subscription":"sub_test_1"}
            """);
        var status = await CheckoutStatusSource(handler).GetAsync("cs_test_1", "cus_test_1", CancellationToken.None);
        Assert.Equal("/v1/checkout/sessions/cs_test_1", handler.Path);
        Assert.Equal(new CheckoutSessionStatus("cs_test_1", "complete", "paid", "sub_test_1"), status);
    }

    /// <summary>Preserves provider session and payment status without interpreting entitlement.</summary>
    /// <param name="sessionStatus">The provider session status.</param>
    /// <param name="paymentStatus">The provider payment status.</param>
    [Theory]
    [InlineData("open", "unpaid")]
    [InlineData("expired", "unpaid")]
    [InlineData("complete", "unpaid")]
    [InlineData("complete", "no_payment_required")]
    public async Task GetCheckoutStatus_PreservesProviderStatuses(string sessionStatus, string paymentStatus)
    {
        using var handler = new RecordingHandler($$"""
            {"id":"cs_test_1","object":"checkout.session","customer":"cus_test_1","livemode":false,
            "mode":"subscription","status":"{{sessionStatus}}","payment_status":"{{paymentStatus}}","subscription":null}
            """);
        var status = await CheckoutStatusSource(handler).GetAsync("cs_test_1", "cus_test_1", CancellationToken.None);
        Assert.Equal(sessionStatus, status.Status);
        Assert.Equal(paymentStatus, status.PaymentStatus);
        Assert.Null(status.SubscriptionReference);
    }

    /// <summary>Rejects Checkout responses that are incomplete, live, or belong to a different customer.</summary>
    [Theory]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_other\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":true,\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"payment\",\"status\":\"complete\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"complete\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"unknown\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"unknown\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_other\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"paid\"}")]
    [InlineData("{\"id\":\"cs_test_1\",\"object\":\"checkout.session\",\"customer\":\"cus_test_1\",\"livemode\":false,\"mode\":\"subscription\",\"status\":\"complete\",\"payment_status\":\"paid\",\"subscription\":\"sub_bad/value\"}")]
    public async Task GetCheckoutStatus_RejectsInvalidProviderResponse(string response)
    {
        using var handler = new RecordingHandler(response);
        await Assert.ThrowsAsync<InvalidDataException>(() => CheckoutStatusSource(handler).GetAsync("cs_test_1", "cus_test_1", CancellationToken.None));
    }

    /// <summary>Rejects live or malformed Checkout references before contacting Stripe.</summary>
    [Theory]
    [InlineData("cs_live_123")]
    [InlineData("cs_test_")]
    [InlineData("cs_test_bad/value")]
    public async Task GetCheckoutStatus_RejectsInvalidReference(string reference)
    {
        using var handler = new RecordingHandler("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => CheckoutStatusSource(handler).GetAsync(reference, "cus_test_1", CancellationToken.None));
        Assert.Null(handler.Path);
    }

    private static Task[] CreateBlockedOperations(HttpMessageHandler customer, HttpMessageHandler checkout, HttpMessageHandler portal,
        HttpMessageHandler status, HttpMessageHandler replacement, CancellationToken cancellationToken)
    {
        var accountId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var returnUrl = new Uri("https://app.example.test/billing");
        var request = new CheckoutRequest(accountId, operationId, "cus_test_1", [new CheckoutLine("price_one", 1)], returnUrl, returnUrl);
        return
        [
            Gateway(customer).CreateCustomerAsync(accountId, operationId, cancellationToken),
            Gateway(checkout).CreateCheckoutAsync(request, cancellationToken),
            Gateway(portal).CreatePortalAsync(accountId, operationId, "cus_test_1", "bpc_test_1", returnUrl, cancellationToken),
            CheckoutStatusSource(status).GetAsync("cs_test_1", "cus_test_1", cancellationToken),
            ReplacementValidator(replacement).EnsureReplaceableAsync("cs_test_1", "cus_test_1", cancellationToken)
        ];
    }

    private static StripePaymentGateway Gateway(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripePaymentGateway(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeCancellationPortalGateway CancellationGateway(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeCancellationPortalGateway(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeSubscriptionReader Reader(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeSubscriptionReader(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeInvoiceReader InvoiceReader(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeInvoiceReader(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeCheckoutStatusSource CheckoutStatusSource(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeCheckoutStatusSource(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeCheckoutReplacementValidator ReplacementValidator(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeCheckoutReplacementValidator(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private static StripeCheckoutPriceValidator CheckoutPriceValidator(HttpMessageHandler handler)
    {
        var http = new SystemNetHttpClient(new HttpClient(handler), maxNetworkRetries: 0);
        return new StripeCheckoutPriceValidator(new StripeClient("sk_test_not_a_real_key", httpClient: http));
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The simulated provider request unexpectedly continued.");
        }
    }

    private sealed class BlockingBodyHandler : HttpMessageHandler
    {
        private readonly BlockingStream stream = new();
        public TaskCompletionSource ReadStarted => stream.ReadStarted;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                stream.Dispose();
            base.Dispose(disposing);
        }
    }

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

    private sealed class RecordingHandler(params string[] responses) : HttpMessageHandler
    {
        private int index;
        public string? Path { get; private set; }
        public List<string> Paths { get; } = [];
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public string? IdempotencyKey { get; private set; }
        public string Body { get; private set; } = string.Empty;
        public string Query { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            Paths.Add(Path ?? throw new InvalidOperationException("The request has no path."));
            Query = WebUtility.UrlDecode(request.RequestUri?.Query) ?? string.Empty;
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
            Body = request.Content is null ? string.Empty : WebUtility.UrlDecode(await request.Content.ReadAsStringAsync(cancellationToken));
            if (index >= responses.Length)
                throw new InvalidOperationException("No test response is configured for the provider request.");
            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(responses[index++], Encoding.UTF8, "application/json")
            };
        }
    }
}
