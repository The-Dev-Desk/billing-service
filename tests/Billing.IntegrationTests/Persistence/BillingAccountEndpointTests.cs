using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Billing.Infrastructure.Payments;
using Billing.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Billing.IntegrationTests.Persistence;

/// <summary>Exercises authenticated development payer endpoints against SQL Server.</summary>
[Collection("BillingSql")]
public sealed class BillingAccountEndpointTests
{
    private const string Issuer = "https://issuer.example.test/";
    private const string Audience = "https://billing.example.test/";
    private const string ClaimNamespace = "https://claims.example.test/";
    private readonly SqlFixture fixture;

    /// <summary>Creates endpoint tests using an isolated database.</summary>
    /// <param name="fixture">The migrated SQL Server fixture.</param>
    public BillingAccountEndpointTests(SqlFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Creates a payer idempotently and links a second authorized organization.</summary>
    [Fact]
    public async Task Accounts_CreateAndLinkAuthorizedOrganizations()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        await using var factory = CreateFactory("Development", key, authorizer);
        using var client = Client(factory);
        var token = Token(key);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var first = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        using var replay = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await first.Content.ReadFromJsonAsync<BillingAccount>();
        var replayedAccount = await replay.Content.ReadFromJsonAsync<BillingAccount>();

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.NotNull(account);
        Assert.Equal(account, replayedAccount);
        Assert.Equal(authority, account.AuthorityOrganizationId);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());

        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        using var repeat = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
        Assert.All(authorizer.SeenTokens, value => Assert.Equal(token, value));
        await using var context = fixture.CreateContext();
        Assert.Equal(account.Id, (await context.BillingOrganizations.SingleAsync(item => item.OrganizationId == target)).BillingAccountId);
    }

    /// <summary>Returns a payer only to its currently authorized owner with recent MFA.</summary>
    [Fact]
    public async Task Accounts_ReadRequiresCurrentAuthorityAndStrongAuthentication()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority);
        await using var factory = CreateFactory("Development", key, authorizer);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);

        using var read = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("no-store", read.Headers.CacheControl?.ToString());
        Assert.Equal(account, await read.Content.ReadFromJsonAsync<BillingAccount>());
        using var missing = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var empty = await client.GetAsync($"/v1/billing-accounts/{Guid.Empty:D}");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        authorizer.Deny = true;
        using var revoked = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        authorizer.Deny = false;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}");
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>Finds existing shared payers without creating accounts and rechecks both owners on every request.</summary>
    [Fact]
    public async Task Accounts_DiscoverPayerByOrganizationRequiresBothOwners()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var unlinked = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target, unlinked);
        await using var factory = CreateFactory("Development", key, authorizer);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        var unlinkedUrl = $"/v1/billing-accounts/by-organization/{unlinked:D}";
        using var missing = await client.GetAsync(unlinkedUrl);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("no-store", missing.Headers.CacheControl?.ToString());
        await using (var context = fixture.CreateContext())
            Assert.False(await context.BillingOrganizations.AnyAsync(item => item.OrganizationId == unlinked));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        var url = $"/v1/billing-accounts/by-organization/{target:D}";
        using var read = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("no-store", read.Headers.CacheControl?.ToString());
        Assert.Equal(account, await read.Content.ReadFromJsonAsync<BillingAccount>());
        Assert.DoesNotContain("customer", await read.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        using var authorityRead = await client.GetAsync($"/v1/billing-accounts/by-organization/{authority:D}");
        Assert.Equal(account, await authorityRead.Content.ReadFromJsonAsync<BillingAccount>());
        using var empty = await client.GetAsync($"/v1/billing-accounts/by-organization/{Guid.Empty:D}");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        authorizer.DeniedOrganizations.Add(target);
        using var targetRevoked = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, targetRevoked.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(authority);
        using var authorityRevoked = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, authorityRevoked.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>Returns bounded organization pages and checks authority again for each page.</summary>
    [Fact]
    public async Task Accounts_ListOrganizationsPaginatesAndRechecksAuthority()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var linked = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray();
        var authorizer = new TestAuthorizer(linked.Append(authority).ToArray());
        await using var factory = CreateFactory("Development", key, authorizer);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        await using (var context = fixture.CreateContext())
        {
            context.BillingOrganizations.AddRange(linked.Select(id => new BillingOrganizationRecord { OrganizationId = id, BillingAccountId = account.Id }));
            await context.SaveChangesAsync();
        }
        var url = $"/v1/billing-accounts/{account.Id:D}/organizations";
        using var firstResponse = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = await firstResponse.Content.ReadFromJsonAsync<BillingOrganizationPage>();
        Assert.NotNull(first);
        Assert.Equal(20, first.OrganizationIds.Count);
        Assert.NotNull(first.NextCursor);
        var nextUrl = $"{url}?after={first.NextCursor:D}";
        using var secondResponse = await client.GetAsync(nextUrl);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var second = await secondResponse.Content.ReadFromJsonAsync<BillingOrganizationPage>();
        Assert.NotNull(second);
        Assert.Equal(2, second.OrganizationIds.Count);
        Assert.Null(second.NextCursor);
        Assert.True(linked.Append(authority).ToHashSet().SetEquals(first.OrganizationIds.Concat(second.OrganizationIds)));
        authorizer.DeniedOrganizations.Add(second.OrganizationIds.First(id => id != authority));
        using var firstStillAllowed = await client.GetAsync(url);
        using var secondRevoked = await client.GetAsync(nextUrl);
        Assert.Equal(HttpStatusCode.OK, firstStillAllowed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, secondRevoked.StatusCode);
    }

    /// <summary>Lists linked organizations only while the caller owns the payer and every returned organization.</summary>
    [Fact]
    public async Task Accounts_ListOrganizationsRequiresCurrentAuthority()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        await using var factory = CreateFactory("Development", key, authorizer);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        var url = $"/v1/billing-accounts/{account.Id:D}/organizations";
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var page = await response.Content.ReadFromJsonAsync<BillingOrganizationPage>();
        Assert.NotNull(page);
        Assert.Equal(2, page.OrganizationIds.Count);
        Assert.Contains(authority, page.OrganizationIds);
        Assert.Contains(target, page.OrganizationIds);
        Assert.Null(page.NextCursor);
        using var invalidCursor = await client.GetAsync($"{url}?after={Guid.Empty:D}");
        Assert.Equal(HttpStatusCode.BadRequest, invalidCursor.StatusCode);
        using var missing = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/organizations");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        authorizer.DeniedOrganizations.Add(target);
        using var revokedTarget = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, revokedTarget.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(authority);
        using var revokedAuthority = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, revokedAuthority.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>Rejects missing, invalid-audience, expired, and invalid-signature bearer tokens.</summary>
    [Fact]
    public async Task Accounts_RequireValidBearerToken()
    {
        using var rsa = RSA.Create(2048);
        using var otherRsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var otherKey = new RsaSecurityKey(otherRsa) { KeyId = "test-key" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer());
        using var client = Client(factory);
        var body = new { organizationId = Guid.NewGuid() };

        using var missing = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, audience: "wrong"));
        using var wrongAudience = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, expires: DateTime.UtcNow.AddMinutes(-5)));
        using var expired = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(otherKey));
        using var wrongSignature = await client.PostAsJsonAsync("/v1/billing-accounts", body);

        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudience.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSignature.StatusCode);
    }

    /// <summary>Does not link an organization when either owner check fails.</summary>
    [Fact]
    public async Task Accounts_RejectUnauthorizedLink()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority));
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);

        using var response = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var context = fixture.CreateContext();
        Assert.False(await context.BillingOrganizations.AnyAsync(item => item.OrganizationId == target));
    }

    /// <summary>Requires recent MFA from an allowed human client.</summary>
    [Fact]
    public async Task Accounts_RequireRecentStrongAuthentication()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var organizationId = Guid.NewGuid();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(organizationId));
        using var client = Client(factory);
        var body = new { organizationId };

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, mfaAt: DateTimeOffset.UtcNow.AddMinutes(-6)));
        using var stale = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, clientId: "unapproved"));
        using var wrongClient = await client.PostAsJsonAsync("/v1/billing-accounts", body);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, subject: "service@clients"));
        using var machine = await client.PostAsJsonAsync("/v1/billing-accounts", body);

        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrongClient.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, machine.StatusCode);
        await using var context = fixture.CreateContext();
        Assert.False(await context.BillingOrganizations.AnyAsync(item => item.OrganizationId == organizationId));
    }

    /// <summary>Starts test-mode checkout once and replays its durable result.</summary>
    [Fact]
    public async Task Checkout_UsesServerPricesAndReplaysSession()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var gateway = new TestGateway();
        var subscriptionReader = new TestSubscriptionReader();
        var previews = new TestChangePreviewSource();
        var priceValidator = new TestPriceValidator();
        var settings = new Dictionary<string, string?>
        {
            ["Billing:ChangePreviews:Enabled"] = "true",
            ["Billing:Checkout:Prices:analytics"] = "price_analytics"
        };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority, target), true, gateway,
            overrides: settings, subscriptionReader: subscriptionReader, priceValidator: priceValidator).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISubscriptionChangePreviewSource>();
                services.AddSingleton<ISubscriptionChangePreviewSource>(previews);
            }));
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        var proposalUrl = $"/v1/billing-accounts/{account.Id:D}/checkout/proposal";
        using var missingProposal = await client.GetAsync(proposalUrl);
        Assert.Equal(HttpStatusCode.NotFound, missingProposal.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var items = new[]
        {
            new { organizationId = authority, moduleCode = "reports", seats = 2 },
            new { organizationId = target, moduleCode = "reports", seats = 4 },
            new { organizationId = target, moduleCode = "dashboard", seats = 3 }
        };

        using var first = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new { items });
        using var replay = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new { items = items.Reverse() });
        var session = await first.Content.ReadFromJsonAsync<HostedSession>();
        var replayed = await replay.Content.ReadFromJsonAsync<HostedSession>();

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(session, replayed);
        Assert.NotNull(session);
        Assert.Equal("cs_test_1", session.Reference);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(1, gateway.CheckoutCalls);
        Assert.Equal(2, gateway.LastCheckout!.Items.Count);
        Assert.Contains(gateway.LastCheckout.Items, item => item.PriceReference == "price_reports" && item.Quantity == 6);
        Assert.Contains(gateway.LastCheckout.Items, item => item.PriceReference == "price_dashboard" && item.Quantity == 3);
        using var proposalResponse = await client.GetAsync(proposalUrl);
        Assert.Equal(HttpStatusCode.OK, proposalResponse.StatusCode);
        Assert.Equal("no-store", proposalResponse.Headers.CacheControl?.ToString());
        var proposalJson = await proposalResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("price_", proposalJson, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", proposalJson, StringComparison.Ordinal);
        var proposal = await proposalResponse.Content.ReadFromJsonAsync<CheckoutProposal>();
        Assert.NotNull(proposal);
        Assert.True(proposal.SessionRecorded);
        Assert.Equal(3, proposal.Items.Count);
        Assert.Contains(proposal.Items, item => item.OrganizationId == target && item.ModuleCode == "reports" && item.Seats == 4);
        var completionUrl = $"/v1/billing-accounts/{account.Id:D}/checkout/completions/cs_test_1";
        using var missingCompletion = await client.GetAsync(completionUrl);
        Assert.Equal(HttpStatusCode.NotFound, missingCompletion.StatusCode);
        var comparisonUrl = completionUrl + "/quantity-comparison";
        using var missingComparison = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.NotFound, missingComparison.StatusCode);
        Assert.Equal(0, subscriptionReader.ItemCalls);
        var previewUrl = completionUrl + "/change-preview";
        using var missingPreview = await client.PostAsJsonAsync(previewUrl, new { items });
        Assert.Equal(HttpStatusCode.NotFound, missingPreview.StatusCode);
        Assert.Equal(0, previews.Calls);
        await using (var seed = fixture.CreateContext())
        {
            var operation = await seed.Set<ExternalOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Checkout);
            var eventId = $"evt_{Guid.NewGuid():N}";
            var now = DateTimeOffset.UtcNow;
            seed.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "checkout.session.completed", OccurredAt = now, ReceivedAt = now,
                Payload = "{}", ProcessingState = "processed", ProcessedAt = now
            });
            seed.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
            {
                SessionReference = "cs_test_1", BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                SubscriptionReference = "sub_test_1", OperationId = operation.OperationId, RequestData = operation.RequestData,
                RefreshedAt = now, LastEventReference = eventId, PaymentStatus = "unpaid"
            });
            await seed.SaveChangesAsync();
        }
        using var completionResponse = await client.GetAsync(completionUrl);
        Assert.Equal(HttpStatusCode.OK, completionResponse.StatusCode);
        Assert.Equal("no-store", completionResponse.Headers.CacheControl?.ToString());
        var completion = await completionResponse.Content.ReadFromJsonAsync<CheckoutCompletion>();
        Assert.NotNull(completion);
        Assert.Equal("sub_test_1", completion.SubscriptionReference);
        Assert.Equal("unpaid", completion.PaymentStatus);
        Assert.Equal(3, completion.Proposal.Items.Count);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_1", "price_reports", 2, null, null),
            new SubscriptionItemView("si_2", "price_reports", 4, null, null),
            new SubscriptionItemView("si_3", "price_dashboard", 3, null, null)
        ], null);
        using var matches = await client.GetAsync(comparisonUrl);
        var comparison = await matches.Content.ReadFromJsonAsync<CheckoutQuantityComparison>();
        Assert.Equal(HttpStatusCode.OK, matches.StatusCode);
        Assert.Equal("no-store", matches.Headers.CacheControl?.ToString());
        Assert.NotNull(comparison);
        Assert.True(comparison.MatchesOriginal);
        Assert.Null(comparison.IncompleteReason);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_1", "price_reports", 5, null, null),
            new SubscriptionItemView("si_2", "price_dashboard", 3, null, null)
        ], null);
        using var different = await client.GetAsync(comparisonUrl);
        Assert.False((await different.Content.ReadFromJsonAsync<CheckoutQuantityComparison>())!.MatchesOriginal);
        subscriptionReader.ItemsPage = new SubscriptionItemPage([new SubscriptionItemView("si_1", "price_reports", null, null, null)], null);
        using var unknown = await client.GetAsync(comparisonUrl);
        var unknownResult = await unknown.Content.ReadFromJsonAsync<CheckoutQuantityComparison>();
        Assert.Null(unknownResult!.MatchesOriginal);
        Assert.Equal("quantity-unavailable", unknownResult.IncompleteReason);
        subscriptionReader.ItemsPage = new SubscriptionItemPage([new SubscriptionItemView("si_1", "price_reports", 6, null, null)], "si_1");
        using var partial = await client.GetAsync(comparisonUrl);
        var partialResult = await partial.Content.ReadFromJsonAsync<CheckoutQuantityComparison>();
        Assert.Null(partialResult!.MatchesOriginal);
        Assert.Equal("more-items", partialResult.IncompleteReason);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_1", "price_reports", 6, null, null),
            new SubscriptionItemView("si_1", "price_dashboard", 3, null, null)
        ], null);
        using var duplicate = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.InternalServerError, duplicate.StatusCode);
        var changedItems = new[]
        {
            new { organizationId = authority, moduleCode = "reports", seats = 3 },
            new { organizationId = target, moduleCode = "reports", seats = 4 },
            new { organizationId = target, moduleCode = "analytics", seats = 2 }
        };
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_reports", "price_reports", 6, null, null),
            new SubscriptionItemView("si_dashboard", "price_dashboard", 3, null, null)
        ], null, false);
        using var previewResponse = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        Assert.Equal("no-store", previewResponse.Headers.CacheControl?.ToString());
        var estimate = await previewResponse.Content.ReadFromJsonAsync<SubscriptionChangePreview>();
        Assert.NotNull(estimate);
        Assert.Equal(1200, estimate.AmountDue);
        Assert.Equal(gateway.CustomerReference, previews.CustomerReference);
        Assert.Equal("sub_test_1", previews.SubscriptionReference);
        Assert.Contains(previews.Items, item => item == new SubscriptionChangeItem("si_reports", null, 7, false));
        Assert.Contains(previews.Items, item => item == new SubscriptionChangeItem("si_dashboard", null, null, true));
        Assert.Contains(previews.Items, item => item == new SubscriptionChangeItem(null, "price_analytics", 2, false));
        Assert.True(subscriptionReader.LastItemToken.CanBeCanceled);
        Assert.Equal(subscriptionReader.LastItemToken, priceValidator.LastToken);
        Assert.Equal(subscriptionReader.LastItemToken, previews.LastToken);
        subscriptionReader.BlockItemReads = true;
        var previewTimer = System.Diagnostics.Stopwatch.StartNew();
        using var timedOutPreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        previewTimer.Stop();
        subscriptionReader.BlockItemReads = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOutPreview.StatusCode);
        Assert.InRange(previewTimer.Elapsed, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(50));
        Assert.Equal(1, previews.Calls);
        subscriptionReader.ItemsPage = new SubscriptionItemPage([new SubscriptionItemView("si_reports", "price_reports", 99, null, null)], null, false);
        using var driftedPreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Conflict, driftedPreview.StatusCode);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_reports", "price_reports", 6, null, null),
            new SubscriptionItemView("si_dashboard", "price_dashboard", 3, null, null)
        ], "si_dashboard", false);
        using var incompletePreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Conflict, incompletePreview.StatusCode);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_reports_1", "price_reports", 2, null, null),
            new SubscriptionItemView("si_reports_2", "price_reports", 4, null, null),
            new SubscriptionItemView("si_dashboard", "price_dashboard", 3, null, null)
        ], null, false);
        using var ambiguousPreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Conflict, ambiguousPreview.StatusCode);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new SubscriptionItemView("si_reports", "price_reports", 6, null, null),
            new SubscriptionItemView("si_dashboard", "price_dashboard", 3, null, null)
        ], null, false);
        using var unchangedPreview = await client.PostAsJsonAsync(previewUrl, new { items });
        Assert.Equal(HttpStatusCode.Conflict, unchangedPreview.StatusCode);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with { HasPendingUpdate = true, PendingUpdateExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        using var pendingPreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Conflict, pendingPreview.StatusCode);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with { HasPendingUpdate = null, PendingUpdateExpiresAt = null };
        using var unknownPendingPreview = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Conflict, unknownPendingPreview.StatusCode);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with { HasPendingUpdate = false };
        priceValidator.Fail = true;
        using var unsafePrices = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unsafePrices.StatusCode);
        priceValidator.Fail = false;
        using var unlinkedPreview = await client.PostAsJsonAsync(previewUrl,
            new { items = new[] { new { organizationId = Guid.NewGuid(), moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.NotFound, unlinkedPreview.StatusCode);
        Assert.Equal(1, previews.Calls);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(proposalUrl);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        using var completionNoMfa = await client.GetAsync(completionUrl);
        Assert.Equal(HttpStatusCode.Forbidden, completionNoMfa.StatusCode);
        using var comparisonNoMfa = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.Forbidden, comparisonNoMfa.StatusCode);
        using var previewNoMfa = await client.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.Forbidden, previewNoMfa.StatusCode);
        await using var revokedFactory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway,
            overrides: settings, subscriptionReader: subscriptionReader).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISubscriptionChangePreviewSource>();
                services.AddSingleton<ISubscriptionChangePreviewSource>(previews);
            }));
        using var revokedClient = Client(revokedFactory);
        revokedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var revoked = await revokedClient.GetAsync(proposalUrl);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        using var revokedCompletion = await revokedClient.GetAsync(completionUrl);
        Assert.Equal(HttpStatusCode.NotFound, revokedCompletion.StatusCode);
        using var revokedComparison = await revokedClient.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.NotFound, revokedComparison.StatusCode);
        using var revokedPreview = await revokedClient.PostAsJsonAsync(previewUrl, new { items = changedItems });
        Assert.Equal(HttpStatusCode.NotFound, revokedPreview.StatusCode);
        Assert.Equal(14, subscriptionReader.ItemCalls);
        Assert.Equal(1, previews.Calls);
        await using var context = fixture.CreateContext();
        Assert.Equal(gateway.CustomerReference, (await context.BillingAccounts.SingleAsync(item => item.Id == account.Id)).CustomerReference);
        Assert.Equal(2, await context.Set<ExternalOperationRecord>().CountAsync(item => item.BillingAccountId == account.Id));
    }

    /// <summary>Keeps subscription change previews disabled by default and restricted to test-mode checkout.</summary>
    [Fact]
    public async Task ChangePreviews_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var gateway = new TestGateway();
        await using var disabledFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway);
        using var client = Client(disabledFactory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.PostAsJsonAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/completions/cs_test_1/change-preview",
            new { items = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);

        var settings = new Dictionary<string, string?> { ["Billing:ChangePreviews:Enabled"] = "true" };
        using var missingCheckout = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingCheckout.CreateClient());
        using var live = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => live.CreateClient());
        using var production = CreateFactory("Production", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Lists only configured module codes for a currently authorized payer, without a Stripe request.</summary>
    [Fact]
    public async Task CheckoutModules_RequiresAuthorityAndPaginatesWithoutProviderData()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator();
        var codes = Enumerable.Range(0, 21).Select(index => $"module-{index:D2}").ToArray();
        var settings = codes.ToDictionary(code => $"Billing:Checkout:Prices:{code}", code => (string?)$"price_{code.Replace('-', '_')}");
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, overrides: settings, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout/modules";
        using var firstResponse = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("no-store", firstResponse.Headers.CacheControl?.ToString());
        var first = await firstResponse.Content.ReadFromJsonAsync<CheckoutModulePage>();
        Assert.NotNull(first);
        Assert.Equal(20, first.ModuleCodes.Count);
        Assert.NotNull(first.NextCursor);
        Assert.DoesNotContain("price_", await firstResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var secondResponse = await client.GetAsync($"{url}?startingAfter={Uri.EscapeDataString(first.NextCursor)}");
        var second = await secondResponse.Content.ReadFromJsonAsync<CheckoutModulePage>();
        Assert.NotNull(second);
        Assert.Null(second.NextCursor);
        var expected = codes.Append("dashboard").Append("reports").OrderBy(code => code, StringComparer.Ordinal);
        Assert.Equal(expected, first.ModuleCodes.Concat(second.ModuleCodes));
        using var invalid = await client.GetAsync($"{url}?startingAfter=");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var repeated = await client.GetAsync($"{url}?startingAfter=module-01&startingAfter=module-02");
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var missing = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/modules");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        authorizer.Deny = true;
        using var revoked = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        authorizer.Deny = false;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
        Assert.Equal(0, validator.Calls);
        await using var disabledFactory = CreateFactory("Development", key, authorizer);
        using var disabledClient = Client(disabledFactory);
        disabledClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await disabledClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
    }

    /// <summary>Keeps non-mutating Checkout validation opt-in and limited to development test mode.</summary>
    [Fact]
    public async Task CheckoutValidation_RequiresOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var gateway = new TestGateway();
        await using var disabledFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway);
        using var client = Client(disabledFactory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.PostAsJsonAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/validate", new { items = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        var settings = new Dictionary<string, string?> { ["Billing:CheckoutValidation:Enabled"] = "true" };
        using var missingCheckout = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingCheckout.CreateClient());
        using var live = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => live.CreateClient());
        using var production = CreateFactory("Production", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Validates only server-resolved prices after authorization without creating Stripe resources or journal entries.</summary>
    [Fact]
    public async Task CheckoutValidation_ValidatesAuthorizedPricesWithoutCreatingResources()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator();
        var settings = new Dictionary<string, string?>
        {
            ["Billing:CheckoutValidation:Enabled"] = "true", ["Billing:Checkout:Prices:analytics"] = "price_analytics"
        };
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, overrides: settings, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout/validate";
        var items = new[]
        {
            new { organizationId = authority, moduleCode = "reports", seats = 2, priceReference = "price_untrusted" },
            new { organizationId = target, moduleCode = "reports", seats = 3, priceReference = "price_untrusted" },
            new { organizationId = target, moduleCode = "analytics", seats = 1, priceReference = "price_untrusted" }
        };
        using var valid = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.NoContent, valid.StatusCode);
        Assert.Equal("no-store", valid.Headers.CacheControl?.ToString());
        Assert.Equal(new[] { "price_analytics", "price_reports" }, validator.LastPrices);
        Assert.True(validator.LastTokenCanBeCanceled);
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
        await using (var context = fixture.CreateContext())
        {
            Assert.Null((await context.BillingAccounts.SingleAsync(item => item.Id == account.Id)).CustomerReference);
            Assert.Equal(0, await context.Set<ExternalOperationRecord>().CountAsync(item => item.BillingAccountId == account.Id));
        }
        validator.Fail = true;
        using var invalidPrice = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, invalidPrice.StatusCode);
        Assert.Equal("300", invalidPrice.Headers.RetryAfter?.ToString());
        validator.Fail = false;
        var beforeRejections = validator.Calls;
        using var unknownModule = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = authority, moduleCode = "unknown", seats = 1 } } });
        Assert.Equal(HttpStatusCode.BadRequest, unknownModule.StatusCode);
        using var unlinked = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = Guid.NewGuid(), moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.NotFound, unlinked.StatusCode);
        authorizer.DeniedOrganizations.Add(target);
        using var revoked = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(beforeRejections, validator.Calls);
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
        authorizer.DeniedOrganizations.Clear();
        validator.Block = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var timedOut = await client.PostAsJsonAsync(url, new { items });
        timer.Stop();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(50));
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
        validator.Block = false;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>Keeps change-status reads opt-in and restricted to development test-mode Checkout.</summary>
    [Fact]
    public async Task ChangeQueries_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var gateway = new TestGateway();
        await using var disabledFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway);
        using var client = Client(disabledFactory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/completions/cs_test_1/changes/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        using var disabledComparison = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/completions/cs_test_1/changes/{Guid.NewGuid():D}/quantity-comparison");
        Assert.Equal(HttpStatusCode.NotFound, disabledComparison.StatusCode);
        var settings = new Dictionary<string, string?> { ["Billing:ChangeQueries:Enabled"] = "true" };
        using var missingCheckout = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingCheckout.CreateClient());
        using var live = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => live.CreateClient());
        using var production = CreateFactory("Production", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Reads a recorded change only when the caller owns the original and desired organizations.</summary>
    [Fact]
    public async Task ChangeQueries_RequireCurrentAuthorityAndReturnOnlyJournalStatus()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var originalOrganization = Guid.NewGuid();
        var desiredOrganization = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, originalOrganization, desiredOrganization);
        var gateway = new TestGateway { CheckoutPrefix = $"cs_test_{Guid.NewGuid():N}_" };
        var subscription = $"sub_{Guid.NewGuid():N}";
        var subscriptionReader = new TestSubscriptionReader { SubscriptionReference = subscription };
        var changeInvoice = new TestSubscriptionChangeInvoiceSource();
        var settings = new Dictionary<string, string?> { ["Billing:ChangeQueries:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, overrides: settings,
            subscriptionReader: subscriptionReader, changeInvoiceSource: changeInvoice);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var originalLink = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = originalOrganization });
        using var desiredLink = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = desiredOrganization });
        Assert.Equal(HttpStatusCode.NoContent, originalLink.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, desiredLink.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new
        {
            items = new[]
            {
                new { organizationId = authority, moduleCode = "reports", seats = 2 },
                new { organizationId = originalOrganization, moduleCode = "reports", seats = 1 }
            }
        });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var session = await checkout.Content.ReadFromJsonAsync<HostedSession>();
        Assert.NotNull(session);
        var changeId = Guid.NewGuid();
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout/completions/{session.Reference}/changes/{changeId:D}";
        var comparisonUrl = url + "/quantity-comparison";
        using var missingCompletion = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, missingCompletion.StatusCode);
        using var missingComparison = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.NotFound, missingComparison.StatusCode);
        Assert.Equal(0, subscriptionReader.ItemCalls);
        await using (var context = fixture.CreateContext())
        {
            var checkoutRecord = await context.Set<ExternalOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id &&
                item.Kind == (int)ExternalOperationKind.Checkout);
            var eventId = $"evt_{Guid.NewGuid():N}";
            var now = DateTimeOffset.UtcNow;
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "checkout.session.completed", OccurredAt = now, ReceivedAt = now,
                Payload = "{}", ProcessingState = "processed", ProcessedAt = now
            });
            context.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
            {
                SessionReference = session.Reference, BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                SubscriptionReference = subscription, OperationId = checkoutRecord.OperationId, RequestData = checkoutRecord.RequestData,
                 RefreshedAt = now, LastEventReference = eventId, PaymentStatus = "unpaid"
            });
            await context.SaveChangesAsync();
        }
        using var missingChange = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, missingChange.StatusCode);
        var provider = new StripeSubscriptionChangeSubmission(account.Id, changeId, gateway.CustomerReference, subscription,
            [new("si_reports", null, 4, false)]);
        var page = new SubscriptionItemPage([new("si_reports", "price_reports", 3, null, null)], null, false);
        var catalog = new CheckoutCatalog([new("reports", "price_reports")], new Uri("https://example.test/success"), new Uri("https://example.test/cancel"));
        var desired = new[] { new ModulePurchase(authority, "reports", 2), new ModulePurchase(desiredOrganization, "reports", 2) };
        var request = SubscriptionChangeJournalRequest.Create(session.Reference, provider, page, desired, catalog);
        var journal = new SubscriptionChangeJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(account.Id, subscription, changeId, request.CanonicalData, CancellationToken.None);
        Assert.Equal(SubscriptionChangeClaimStatus.Acquired, claim.Status);
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("price_", json, StringComparison.Ordinal);
        Assert.DoesNotContain("cus_", json, StringComparison.Ordinal);
        Assert.DoesNotContain("si_", json, StringComparison.Ordinal);
        var status = await response.Content.ReadFromJsonAsync<SubscriptionChangeStatus>();
        Assert.NotNull(status);
        Assert.Equal(changeId, status.OperationId);
        Assert.Equal(session.Reference, status.SessionReference);
        Assert.Equal(subscription, status.SubscriptionReference);
        Assert.Equal(2, status.ProposedItems.Count);
        Assert.Contains(status.ProposedItems, item => item.OrganizationId == desiredOrganization && item.Seats == 2);
        Assert.Null(status.SubmittedAt);
        Assert.Null(status.ObservedPendingUpdate);
        Assert.Null(status.ObservedPendingMarkerMatches);
        Assert.Equal(0, status.ObservedInvoiceCreationEvents);
        Assert.Null(status.Invoice);
        Assert.Equal(0, changeInvoice.Calls);
        var requestKey = StripeOperationHelpers.Request("subscription-change", account.Id, changeId).IdempotencyKey!;
        var invoiceReference = $"in_{Guid.NewGuid():N}";
        var matchingEvent = $"evt_{Guid.NewGuid():N}";
        var badEvent = $"evt_{Guid.NewGuid():N}";
        string EventPayload(string eventReference, string customerReference, string eventKey) => System.Text.Json.JsonSerializer.Serialize(new
        {
            id = eventReference, @object = "event", type = "invoice.created", livemode = false,
            request = new { idempotency_key = eventKey },
            data = new { @object = new { id = invoiceReference, @object = "invoice", customer = customerReference, livemode = false,
                parent = new { type = "subscription_details", subscription_details = new { subscription } } } }
        });
        async Task RecordInvoiceEventAsync(string eventReference, string customerReference, string eventKey)
        {
            var inbox = new StripeWebhookInbox(fixture.CreateContextFactory());
            await inbox.RecordAsync(new VerifiedProviderEvent(eventReference, "invoice.created", DateTimeOffset.UtcNow,
                EventPayload(eventReference, customerReference, eventKey)), CancellationToken.None);
        }
        await RecordInvoiceEventAsync(matchingEvent, gateway.CustomerReference, requestKey);
        await RecordInvoiceEventAsync($"evt_{Guid.NewGuid():N}", gateway.CustomerReference, requestKey.ToUpperInvariant());
        using var correlated = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, correlated.StatusCode);
        var correlatedStatus = await correlated.Content.ReadFromJsonAsync<SubscriptionChangeStatus>();
        Assert.NotNull(correlatedStatus);
        Assert.Equal(1, correlatedStatus.ObservedInvoiceCreationEvents);
        Assert.NotNull(correlatedStatus.Invoice);
        Assert.Equal("open", correlatedStatus.Invoice.Status);
        Assert.Equal(new Uri("https://invoice.stripe.com/test"), correlatedStatus.Invoice.HostedUrl);
        Assert.Equal(1, changeInvoice.Calls);
        Assert.Equal(invoiceReference, changeInvoice.InvoiceReference);
        Assert.Equal(gateway.CustomerReference, changeInvoice.CustomerReference);
        Assert.Equal(subscription, changeInvoice.SubscriptionReference);
        var correlatedJson = await correlated.Content.ReadAsStringAsync();
        Assert.DoesNotContain(invoiceReference, correlatedJson, StringComparison.Ordinal);
        Assert.DoesNotContain(requestKey, correlatedJson, StringComparison.Ordinal);
        authorizer.DeniedOrganizations.Add(desiredOrganization);
        using var deniedWithValidEvent = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, deniedWithValidEvent.StatusCode);
        Assert.Equal(1, changeInvoice.Calls);
        authorizer.DeniedOrganizations.Clear();
        changeInvoice.OnRead = () =>
        {
            authorizer.DeniedOrganizations.Add(desiredOrganization);
            return Task.CompletedTask;
        };
        using var revokedDuringProviderRead = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, revokedDuringProviderRead.StatusCode);
        Assert.Equal(2, changeInvoice.Calls);
        authorizer.DeniedOrganizations.Clear();
        var concurrentEvent = $"evt_{Guid.NewGuid():N}";
        changeInvoice.OnRead = () => RecordInvoiceEventAsync(concurrentEvent, gateway.CustomerReference, requestKey);
        using var ambiguousDuringProviderRead = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, ambiguousDuringProviderRead.StatusCode);
        var ambiguousStatus = await ambiguousDuringProviderRead.Content.ReadFromJsonAsync<SubscriptionChangeStatus>();
        Assert.NotNull(ambiguousStatus);
        Assert.Equal(2, ambiguousStatus.ObservedInvoiceCreationEvents);
        Assert.Null(ambiguousStatus.Invoice);
        Assert.Equal(3, changeInvoice.Calls);
        changeInvoice.OnRead = null;
        await using (var context = fixture.CreateContext())
        {
            var concurrent = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == concurrentEvent);
            context.Remove(concurrent);
            await context.SaveChangesAsync();
        }
        await RecordInvoiceEventAsync(badEvent, "cus_other", requestKey);
        using var conflictingEventResponse = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.InternalServerError, conflictingEventResponse.StatusCode);
        authorizer.DeniedOrganizations.Add(desiredOrganization);
        using var deniedWithConflictingEvent = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, deniedWithConflictingEvent.StatusCode);
        Assert.Equal(3, changeInvoice.Calls);
        authorizer.DeniedOrganizations.Clear();
        await using (var context = fixture.CreateContext())
        {
            var invalid = await context.Set<StripeWebhookRecord>().SingleAsync(item => item.Reference == badEvent);
            context.Remove(invalid);
            await context.SaveChangesAsync();
        }
        await RecordInvoiceEventAsync($"evt_{Guid.NewGuid():N}", gateway.CustomerReference, requestKey);
        await RecordInvoiceEventAsync($"evt_{Guid.NewGuid():N}", gateway.CustomerReference, requestKey);
        using var multiple = await client.GetAsync(url);
        var multipleStatus = await multiple.Content.ReadFromJsonAsync<SubscriptionChangeStatus>();
        Assert.NotNull(multipleStatus);
        Assert.Equal(2, multipleStatus.ObservedInvoiceCreationEvents);
        Assert.Null(multipleStatus.Invoice);
        Assert.Equal(3, changeInvoice.Calls);
        subscriptionReader.ItemsPage = new SubscriptionItemPage([new("si_reports", "price_reports", 3, null, null)], null, false);
        using var baselineResponse = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.OK, baselineResponse.StatusCode);
        Assert.Equal("no-store", baselineResponse.Headers.CacheControl?.ToString());
        var baselineComparison = await baselineResponse.Content.ReadFromJsonAsync<SubscriptionChangeQuantityComparison>();
        Assert.NotNull(baselineComparison);
        Assert.True(baselineComparison.MatchesBaseline);
        Assert.False(baselineComparison.MatchesProposed);
        Assert.Null(baselineComparison.IncompleteReason);
        Assert.False(baselineComparison.HasPendingUpdate);
        Assert.Equal(gateway.CustomerReference, subscriptionReader.ItemCustomerReference);
        Assert.Equal(subscription, subscriptionReader.ItemSubscriptionReference);
        Assert.DoesNotContain("price_", await baselineResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with
        {
            Items = [new("si_reports", "price_reports", 4, null, null)],
            HasPendingUpdate = true,
            PendingUpdateExpiresAt = DateTimeOffset.FromUnixTimeSeconds(1900000000)
        };
        using var proposedResponse = await client.GetAsync(comparisonUrl);
        var proposedComparison = await proposedResponse.Content.ReadFromJsonAsync<SubscriptionChangeQuantityComparison>();
        Assert.NotNull(proposedComparison);
        Assert.False(proposedComparison.MatchesBaseline);
        Assert.True(proposedComparison.MatchesProposed);
        Assert.True(proposedComparison.HasPendingUpdate);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1900000000), proposedComparison.PendingUpdateExpiresAt);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with
        {
            Items = [new("si_reports", "price_reports", 9, null, null)], HasPendingUpdate = false, PendingUpdateExpiresAt = null
        };
        using var driftResponse = await client.GetAsync(comparisonUrl);
        var driftComparison = await driftResponse.Content.ReadFromJsonAsync<SubscriptionChangeQuantityComparison>();
        Assert.NotNull(driftComparison);
        Assert.False(driftComparison.MatchesBaseline);
        Assert.False(driftComparison.MatchesProposed);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with { NextCursor = "si_reports" };
        using var partialResponse = await client.GetAsync(comparisonUrl);
        var partialComparison = await partialResponse.Content.ReadFromJsonAsync<SubscriptionChangeQuantityComparison>();
        Assert.NotNull(partialComparison);
        Assert.Null(partialComparison.MatchesBaseline);
        Assert.Null(partialComparison.MatchesProposed);
        Assert.Equal("more-items", partialComparison.IncompleteReason);
        subscriptionReader.ItemsPage = subscriptionReader.ItemsPage with
        {
            Items = [new("si_reports", "price_reports", null, null, null)], NextCursor = null, HasPendingUpdate = null
        };
        using var unknownResponse = await client.GetAsync(comparisonUrl);
        var unknownComparison = await unknownResponse.Content.ReadFromJsonAsync<SubscriptionChangeQuantityComparison>();
        Assert.NotNull(unknownComparison);
        Assert.Null(unknownComparison.MatchesBaseline);
        Assert.Null(unknownComparison.MatchesProposed);
        Assert.Null(unknownComparison.HasPendingUpdate);
        Assert.Equal("quantity-unavailable", unknownComparison.IncompleteReason);
        subscriptionReader.ItemsPage = new SubscriptionItemPage(
        [
            new("si_reports", "price_reports", 3, null, null),
            new("si_reports", "price_other", 1, null, null)
        ], null, false);
        using var duplicateItems = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.InternalServerError, duplicateItems.StatusCode);
        subscriptionReader.ItemsPage = new SubscriptionItemPage([new("si_reports", "price_reports", 3, null, null)], null, true);
        using var invalidPending = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.InternalServerError, invalidPending.StatusCode);
        subscriptionReader.BlockItemReads = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var timedOut = await client.GetAsync(comparisonUrl);
        timer.Stop();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(50));
        subscriptionReader.BlockItemReads = false;
        var expiration = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        Assert.True(await journal.MarkSubmittedAsync(account.Id, changeId, claim.LeaseId!.Value,
            new SubscriptionChangeAcknowledgement(true, expiration, true, "in_latest", false), CancellationToken.None));
        using var submitted = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var submittedStatus = await submitted.Content.ReadFromJsonAsync<SubscriptionChangeStatus>();
        Assert.NotNull(submittedStatus);
        Assert.NotNull(submittedStatus.SubmittedAt);
        Assert.True(submittedStatus.ObservedPendingUpdate);
        Assert.Equal(expiration, submittedStatus.ObservedPendingUpdateExpiresAt);
        Assert.False(submittedStatus.ObservedPendingMarkerMatches);
        Assert.DoesNotContain("in_latest", await submitted.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("billing_change_operation", await submitted.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        authorizer.DeniedOrganizations.Add(originalOrganization);
        var callsBeforeRejection = subscriptionReader.ItemCalls;
        using var originalRevoked = await client.GetAsync(url);
        using var originalComparisonRevoked = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.NotFound, originalRevoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, originalComparisonRevoked.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(desiredOrganization);
        using var desiredRevoked = await client.GetAsync(url);
        using var desiredComparisonRevoked = await client.GetAsync(comparisonUrl);
        Assert.Equal(HttpStatusCode.NotFound, desiredRevoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, desiredComparisonRevoked.StatusCode);
        Assert.Equal(callsBeforeRejection, subscriptionReader.ItemCalls);
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(authority);
        using var payerRevoked = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, payerRevoked.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        using var wrongSession = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/checkout/completions/cs_test_other/changes/{changeId:D}");
        Assert.Equal(HttpStatusCode.NotFound, wrongSession.StatusCode);
        using var wrongOperation = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/checkout/completions/{session.Reference}/changes/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, wrongOperation.StatusCode);
        using var emptyOperation = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/checkout/completions/{session.Reference}/changes/{Guid.Empty:D}");
        Assert.Equal(HttpStatusCode.BadRequest, emptyOperation.StatusCode);
        using var liveSession = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/checkout/completions/cs_live_1/changes/{changeId:D}");
        Assert.Equal(HttpStatusCode.BadRequest, liveSession.StatusCode);
        var foreignProvider = new StripeSubscriptionChangeSubmission(account.Id, changeId, "cus_foreign", subscription,
            [new("si_reports", null, 4, false)]);
        var foreignRequest = SubscriptionChangeJournalRequest.Create(session.Reference, foreignProvider, page, desired, catalog);
        await using (var context = fixture.CreateContext())
        {
            var change = await context.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id && item.OperationId == changeId);
            change.RequestData = foreignRequest.CanonicalData;
            await context.SaveChangesAsync();
        }
        using var conflicting = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.InternalServerError, conflicting.StatusCode);
        Assert.DoesNotContain("cus_foreign", await conflicting.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    /// <summary>Resumes only the specified authorized operation using its journaled purchases.</summary>
    [Fact]
    public async Task CheckoutRecovery_ResumesCurrentOperationAndReauthorizes()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        var gateway = new TestGateway();
        var validator = new TestPriceValidator { Fail = true };
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);

        var operation = Guid.NewGuid();
        var resumeUrl = $"/v1/billing-accounts/{account.Id:D}/checkout/operations/{operation:D}/resume";
        using var missing = await client.PostAsync(resumeUrl, null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(0, gateway.CustomerCalls);
        client.DefaultRequestHeaders.Add("Idempotency-Key", operation.ToString("D"));
        using var start = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = target, moduleCode = "reports", seats = 2 } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        Assert.Equal(0, gateway.CheckoutCalls);

        using var wrong = await client.PostAsync($"/v1/billing-accounts/{account.Id:D}/checkout/operations/{Guid.NewGuid():D}/resume", null);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.PostAsync(resumeUrl, null);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        authorizer.DeniedOrganizations.Add(target);
        using var denied = await client.PostAsync(resumeUrl, null);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        authorizer.DeniedOrganizations.Clear();

        var changed = new Dictionary<string, string?> { ["Billing:Checkout:Prices:reports"] = "price_changed" };
        await using var changedFactory = CreateFactory("Development", key, authorizer, true, gateway, overrides: changed, priceValidator: validator);
        using var changedClient = Client(changedFactory);
        changedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var conflict = await changedClient.PostAsync(resumeUrl, null);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(0, gateway.CheckoutCalls);

        validator.Fail = false;
        using var resumed = await client.PostAsync(resumeUrl, null);
        using var replayed = await client.PostAsync(resumeUrl, null);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal("no-store", resumed.Headers.CacheControl?.ToString());
        Assert.Equal(await resumed.Content.ReadFromJsonAsync<HostedSession>(), await replayed.Content.ReadFromJsonAsync<HostedSession>());
        Assert.Equal(1, gateway.CheckoutCalls);
        Assert.Equal(2, Assert.Single(gateway.LastCheckout!.Items).Quantity);
    }

    /// <summary>Does not create a provider customer when recovering an inconsistent journal.</summary>
    [Fact]
    public async Task CheckoutRecovery_RequiresExistingCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var validator = new TestPriceValidator { Fail = true };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var operation = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("Idempotency-Key", operation.ToString("D"));
        using var start = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        Assert.Equal(1, gateway.CustomerCalls);
        await using (var context = fixture.CreateContext())
        {
            var storedAccount = await context.BillingAccounts.SingleAsync(item => item.Id == account.Id);
            storedAccount.CustomerReference = null;
            var customer = await context.Set<ExternalOperationRecord>().SingleAsync(item =>
                item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Customer);
            context.Remove(customer);
            await context.SaveChangesAsync();
        }

        using var resumed = await client.PostAsync($"/v1/billing-accounts/{account.Id:D}/checkout/operations/{operation:D}/resume", null);
        Assert.Equal(HttpStatusCode.Conflict, resumed.StatusCode);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Respects an uncertain provider call's lease and retries with the original operation.</summary>
    [Fact]
    public async Task CheckoutRecovery_RespectsLeaseAfterUncertainProviderCall()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway { TimeoutCheckout = true };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var operation = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("Idempotency-Key", operation.ToString("D"));
        using var start = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout/operations/{operation:D}/resume";
        using var busy = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.NotNull(busy.Headers.RetryAfter);
        Assert.Equal(1, gateway.CheckoutCalls);

        await using (var context = fixture.CreateContext())
        {
            var entry = await context.Set<ExternalOperationRecord>().SingleAsync(item =>
                item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Checkout);
            entry.LeaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await context.SaveChangesAsync();
        }
        gateway.TimeoutCheckout = false;
        using var resumed = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.Equal(2, gateway.CheckoutCalls);
        Assert.Equal(operation, gateway.LastCheckout!.OperationId);
    }

    /// <summary>Does not automatically retry a journaled operation beyond the provider retry window.</summary>
    [Fact]
    public async Task CheckoutRecovery_RequiresReconciliationAfterRetryWindow()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var validator = new TestPriceValidator { Fail = true };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var operation = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("Idempotency-Key", operation.ToString("D"));
        using var start = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, start.StatusCode);
        await using (var context = fixture.CreateContext())
        {
            var entry = await context.Set<ExternalOperationRecord>().SingleAsync(item =>
                item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Checkout);
            entry.CreatedAt = DateTimeOffset.UtcNow.AddHours(-24);
            await context.SaveChangesAsync();
        }
        validator.Fail = false;
        using var resumed = await client.PostAsync($"/v1/billing-accounts/{account.Id:D}/checkout/operations/{operation:D}/resume", null);
        Assert.Equal(HttpStatusCode.Conflict, resumed.StatusCode);
        Assert.Contains("reconciliation-required", await resumed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Replaces a recorded expired session only for an authorized payer with recent MFA.</summary>
    [Fact]
    public async Task CheckoutReplacement_RequiresAuthorityAndReplays()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var validator = new TestReplacementValidator();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICheckoutReplacementValidator>();
                services.AddSingleton<ICheckoutReplacementValidator>(validator);
            }));
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } };
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var original = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new { items });
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        var replacementOperation = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("Idempotency-Key", replacementOperation.ToString("D"));
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout/replacements/cs_test_1";
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        Assert.Equal(0, validator.Calls);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var first = await client.PostAsJsonAsync(url, new { items });
        using var replay = await client.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Equal("cs_test_2", (await first.Content.ReadFromJsonAsync<HostedSession>())?.Reference);
        Assert.Equal(2, gateway.CheckoutCalls);
        Assert.Equal(gateway.CustomerReference, validator.CustomerReference);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        using var proposal = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/checkout/proposal");
        Assert.DoesNotContain("previousSession", await proposal.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        using var recovered = await client.PostAsync(
            $"/v1/billing-accounts/{account.Id:D}/checkout/operations/{replacementOperation:D}/resume", null);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal("cs_test_2", (await recovered.Content.ReadFromJsonAsync<HostedSession>())?.Reference);
        Assert.Equal(2, gateway.CheckoutCalls);
        await using var deniedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICheckoutReplacementValidator>();
                services.AddSingleton<ICheckoutReplacementValidator>(validator);
            }));
        using var deniedClient = Client(deniedFactory);
        deniedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        deniedClient.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var denied = await deniedClient.PostAsJsonAsync(url, new { items });
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(3, validator.Calls);
        await using var context = fixture.CreateContext();
        Assert.Equal("cs_test_1", (await context.Set<RetiredCheckoutRecord>().SingleAsync(item => item.BillingAccountId == account.Id)).SessionReference);
    }

    /// <summary>Reads Checkout status only for an authorized payer with a recorded session.</summary>
    [Fact]
    public async Task CheckoutStatus_RequiresAuthorityAndRecordedSession()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var source = new TestCheckoutStatusSource();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, checkoutStatusSource: source);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout";
        using var notReady = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        var journal = new ExternalOperationJournal(fixture.CreateContextFactory(), TimeProvider.System);
        var claim = await journal.ClaimAsync(account.Id, ExternalOperationKind.Customer, account.Id, "customer-v1", CancellationToken.None);
        Assert.True(await journal.CompleteAsync(account.Id, ExternalOperationKind.Customer, account.Id, claim.LeaseId!.Value,
            gateway.CustomerReference, null, CancellationToken.None));
        using var noSession = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, noSession.StatusCode);
        Assert.Equal(0, source.Calls);

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync(url,
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var response = await client.GetAsync(url);
        var status = await response.Content.ReadFromJsonAsync<CheckoutSessionStatus>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(new CheckoutSessionStatus("cs_test_1", "complete", "paid", "sub_test_1"), status);
        Assert.Equal(gateway.CustomerReference, source.CustomerReference);
        Assert.Equal(1, source.Calls);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(1, source.Calls);

        await using var deniedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, checkoutStatusSource: source);
        using var deniedClient = Client(deniedFactory);
        deniedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var denied = await deniedClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(1, source.Calls);
    }

    /// <summary>Creates cancellation sessions only for an authorized payer with a recorded customer.</summary>
    [Fact]
    public async Task CancellationPortal_RequiresAuthorityAndRecordedCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var payment = new TestGateway();
        var cancellation = new TestCancellationGateway();
        var settings = CancellationSettings();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, payment,
            overrides: settings, cancellationGateway: cancellation);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var prefix = $"/v1/billing-accounts/{account.Id:D}/subscriptions";
        var url = prefix + "/sub_test_1/cancellation-session";
        using var notReady = await client.PostAsync(url, null);
        using var invalid = await client.PostAsync(prefix + "/invalid/cancellation-session", null);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(0, cancellation.Calls);

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var response = await client.PostAsync(url, null);
        var session = await response.Content.ReadFromJsonAsync<HostedSession>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("bps_test_cancel", session?.Reference);
        Assert.Equal(payment.CustomerReference, cancellation.Customer);
        Assert.Equal("sub_test_1", cancellation.Subscription);
        Assert.Equal("bpc_test_cancel", cancellation.Configuration);
        Assert.Equal(1, cancellation.Calls);
        using var foreign = await client.PostAsync(prefix + "/sub_foreign/cancellation-session", null);
        using var terminal = await client.PostAsync(prefix + "/sub_terminal/cancellation-session", null);
        using var unsafeConfiguration = await client.PostAsync(prefix + "/sub_unsafe/cancellation-session", null);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, terminal.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unsafeConfiguration.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        await using var deniedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, payment,
            overrides: settings, cancellationGateway: cancellation);
        using var deniedClient = Client(deniedFactory);
        deniedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var denied = await deniedClient.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(4, cancellation.Calls);
    }

    /// <summary>Keeps cancellation disabled by default and rejects unsafe startup settings.</summary>
    [Fact]
    public async Task CancellationPortal_RequiresOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var cancellation = new TestCancellationGateway();
        await using var disabledFactory = CreateFactory("Development", key, new TestAuthorizer(authority), cancellationGateway: cancellation);
        using var client = Client(disabledFactory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.PostAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/subscriptions/sub_test_1/cancellation-session", null);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Equal(0, cancellation.Calls);
        using var production = CreateFactory("Production", key, new TestAuthorizer(authority), overrides: CancellationSettings());
        Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        using var live = CreateFactory("Development", key, new TestAuthorizer(authority), stripeKey: "sk_live_not_a_real_key", overrides: CancellationSettings());
        Assert.Throws<InvalidOperationException>(() => live.CreateClient());
        var noAccounts = CancellationSettings();
        noAccounts["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(authority), overrides: noAccounts);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Reads payment intents only for a currently authorized payer with a journaled customer.</summary>
    [Fact]
    public async Task PaymentIntents_RequireAuthorityAndRecordedCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var reader = new TestPaymentIntentReader();
        var settings = new Dictionary<string, string?> { ["Billing:PaymentIntents:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway,
            overrides: settings, paymentIntentReader: reader);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/payment-intents";

        using var notReady = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        Assert.Equal(0, reader.Calls);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var invalid = await client.GetAsync(url + "?startingAfter=in_bad");
        using var repeated = await client.GetAsync(url + "?startingAfter=pi_a&startingAfter=pi_b");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        Assert.Equal(0, reader.Calls);
        using var response = await client.GetAsync(url + "?startingAfter=pi_prior");
        var page = await response.Content.ReadFromJsonAsync<PaymentIntentPage>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.NotNull(page);
        Assert.Equal("pi_test_1", Assert.Single(page.PaymentIntents).Reference);
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var fields = json.RootElement.GetProperty("paymentIntents")[0].EnumerateObject().Select(property => property.Name).Order().ToArray();
        Assert.Equal(new[] { "amount", "amountReceived", "createdAt", "currency", "reference", "status" }, fields);
        Assert.Equal(gateway.CustomerReference, reader.CustomerReference);
        Assert.Equal("pi_prior", reader.StartingAfter);
        Assert.Equal(1, reader.Calls);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await using var unauthorizedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway,
            overrides: settings, paymentIntentReader: reader);
        using var unauthorizedClient = Client(unauthorizedFactory);
        unauthorizedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var unauthorized = await unauthorizedClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, unauthorized.StatusCode);
        Assert.Equal(1, reader.Calls);
    }

    /// <summary>Keeps payment intent queries opt-in and limited to Development with a test key.</summary>
    [Fact]
    public async Task PaymentIntents_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var reader = new TestPaymentIntentReader();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(), paymentIntentReader: reader);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/payment-intents");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Equal(0, reader.Calls);
        var settings = new Dictionary<string, string?> { ["Billing:PaymentIntents:Enabled"] = "true" };
        using var liveFactory = CreateFactory("Development", key, new TestAuthorizer(), stripeKey: "sk_live_not_a_real_key",
            overrides: settings, paymentIntentReader: reader);
        Assert.Throws<InvalidOperationException>(() => liveFactory.CreateClient());
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), overrides: settings, paymentIntentReader: reader);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), overrides: settings, paymentIntentReader: reader);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Rejects unsafe cancellation portal configuration before mapping its endpoint.</summary>
    /// <param name="setting">The configuration setting to replace.</param>
    /// <param name="value">The invalid setting value.</param>
    /// <param name="invalidOperation">Whether the endpoint rejects the URL before settings validation.</param>
    [Theory]
    [InlineData("Billing:Cancellation:Configuration", "bpc_", false)]
    [InlineData("Billing:Cancellation:Configuration", "bpc_bad/value", false)]
    [InlineData("Billing:Cancellation:ReturnUrl", "http://app.example.test/return", false)]
    [InlineData("Billing:Cancellation:ReturnUrl", "", true)]
    public void CancellationPortal_RejectsUnsafeSettings(string setting, string value, bool invalidOperation)
    {
        using var rsa = RSA.Create(2048);
        var settings = CancellationSettings();
        settings[setting] = value;
        using var factory = CreateFactory("Development", new RsaSecurityKey(rsa), new TestAuthorizer(), overrides: settings);
        if (invalidOperation)
            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        else
            Assert.Throws<ArgumentException>(() => factory.CreateClient());
    }

    private static Dictionary<string, string?> CancellationSettings() => new()
    {
        ["Billing:Cancellation:Enabled"] = "true",
        ["Billing:Cancellation:Configuration"] = "bpc_test_cancel",
        ["Billing:Cancellation:ReturnUrl"] = "https://app.example.test/billing"
    };

    /// <summary>Rejects changed checkout parameters and unlinked organizations without another Stripe call.</summary>
    [Fact]
    public async Task Checkout_RejectsConflictsAndUnlinkedOrganizations()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var other = Guid.NewGuid();
        var gateway = new TestGateway();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority, other), true, gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout";

        using var unlinked = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = other, moduleCode = "reports", seats = 1 } } });
        using var unknown = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = authority, moduleCode = "unknown", seats = 1 } } });
        using var first = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        using var changed = await client.PostAsJsonAsync(url, new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 2 } } });

        Assert.Equal(HttpStatusCode.NotFound, unlinked.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Returns a configuration error without creating a Checkout session for incompatible prices.</summary>
    [Fact]
    public async Task Checkout_RejectsIncompatibleStripePrices()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var validator = new TestPriceValidator { Fail = true };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, priceValidator: validator);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var response = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter?.Delta);
        Assert.Equal(1, validator.Calls);
        Assert.Equal(0, gateway.CheckoutCalls);
        validator.Fail = false;
        using var retry = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(2, validator.Calls);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(1, gateway.CheckoutCalls);
    }

    /// <summary>Does not retry an uncertain Stripe failure while its operation lease is active.</summary>
    [Fact]
    public async Task Checkout_ProtectsUncertainProviderFailure()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway { FailCustomer = true };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var body = new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } };

        using var first = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", body);
        using var retry = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", body);

        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Keeps the appropriate operation fenced when a provider creation request times out.</summary>
    /// <param name="customerTimeout">Whether the customer rather than the Checkout request times out.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checkout_ProtectsTimedOutProviderCreation(bool customerTimeout)
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway { TimeoutCustomer = customerTimeout, TimeoutCheckout = !customerTimeout };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        var body = new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } };

        using var first = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", body);
        using var retry = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", body);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal(1, gateway.CustomerCalls);
        Assert.Equal(customerTimeout ? 0 : 1, gateway.CheckoutCalls);
    }

    /// <summary>Fails startup rather than using a live Stripe key in development.</summary>
    [Fact]
    public void Checkout_RejectsLiveStripeKeys()
    {
        using var rsa = RSA.Create(2048);
        using var factory = CreateFactory("Development", new RsaSecurityKey(rsa), new TestAuthorizer(), true,
            new TestGateway(), "sk_live_not_a_real_key");

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    /// <summary>Rejects missing, malformed, empty, or repeated idempotency headers before provider operations.</summary>
    [Fact]
    public async Task Checkout_RequiresOneNonemptyGuidIdempotencyKey()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/checkout";
        var body = new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } };

        using var missing = await client.PostAsJsonAsync(url, body);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-guid");
        using var malformed = await client.PostAsJsonAsync(url, body);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.Empty.ToString("D"));
        using var empty = await client.PostAsJsonAsync(url, body);
        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", new[] { Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D") });
        using var repeated = await client.PostAsJsonAsync(url, body);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Does not expose checkout when its opt-in flag is disabled.</summary>
    [Fact]
    public async Task Checkout_IsDisabledByDefault()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), gateway: gateway);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var response = await client.PostAsJsonAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        using var status = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/checkout");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal(0, gateway.CustomerCalls);
        Assert.Equal(0, gateway.CheckoutCalls);
    }

    /// <summary>Fails startup when enabled checkout lacks a safe redirect or catalog.</summary>
    [Theory]
    [InlineData("Billing:Checkout:SuccessUrl", "http://app.example.test/success", false)]
    [InlineData("Billing:Checkout:CancelUrl", "", true)]
    [InlineData("Billing:Checkout:Prices:reports", "invalid", false)]
    public void Checkout_RejectsUnsafeConfiguration(string setting, string value, bool invalidOperation)
    {
        using var rsa = RSA.Create(2048);
        using var factory = CreateFactory("Development", new RsaSecurityKey(rsa), new TestAuthorizer(), true,
            new TestGateway(), overrides: new Dictionary<string, string?> { [setting] = value });

        if (invalidOperation)
            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        else
            Assert.Throws<ArgumentException>(() => factory.CreateClient());
    }

    /// <summary>Reads provider subscription and invoice state only for the authorized payer and its journaled customer.</summary>
    [Fact]
    public async Task BillingQueries_RequireAuthorityAndRecordedCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var reader = new TestSubscriptionReader();
        var invoices = new TestInvoiceReader();
        var settings = new Dictionary<string, string?> { ["Billing:Subscriptions:Enabled"] = "true", ["Billing:Invoices:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway,
            overrides: settings, subscriptionReader: reader, invoiceReader: invoices);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/subscriptions";
        var invoiceUrl = $"/v1/billing-accounts/{account.Id:D}/invoices";
        using var notReady = await client.GetAsync(url);
        using var invoiceNotReady = await client.GetAsync(invoiceUrl);
        using var invalid = await client.GetAsync(url + "?startingAfter=bad");
        using var repeated = await client.GetAsync(url + "?startingAfter=sub_a&startingAfter=sub_b");
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, invoiceNotReady.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        Assert.Equal(0, reader.Calls);
        Assert.Equal(0, invoices.Calls);

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var response = await client.GetAsync(url + "?startingAfter=sub_prior");
        var page = await response.Content.ReadFromJsonAsync<SubscriptionPage>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.NotNull(page);
        Assert.Equal("sub_test_1", Assert.Single(page.Subscriptions).Reference);
        Assert.Equal(gateway.CustomerReference, reader.CustomerReference);
        Assert.Equal("sub_prior", reader.StartingAfter);
        Assert.Equal(1, reader.Calls);

        using var itemsInvalid = await client.GetAsync(url + "/sub_test_1/items?startingAfter=in_bad");
        using var itemsForeign = await client.GetAsync(url + "/sub_foreign/items");
        using var itemsResponse = await client.GetAsync(url + "/sub_test_1/items?startingAfter=si_prior");
        var itemPage = await itemsResponse.Content.ReadFromJsonAsync<SubscriptionItemPage>();
        Assert.Equal(HttpStatusCode.BadRequest, itemsInvalid.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, itemsForeign.StatusCode);
        Assert.Equal(HttpStatusCode.OK, itemsResponse.StatusCode);
        Assert.Equal("no-store", itemsResponse.Headers.CacheControl?.ToString());
        Assert.NotNull(itemPage);
        Assert.Equal("si_test_1", Assert.Single(itemPage.Items).Reference);
        Assert.Equal("si_prior", reader.ItemCursor);
        Assert.Equal(2, reader.ItemCalls);

        using var invoiceInvalid = await client.GetAsync(invoiceUrl + "?startingAfter=sub_prior");
        using var invoiceRepeated = await client.GetAsync(invoiceUrl + "?startingAfter=in_a&startingAfter=in_b");
        using var invoiceResponse = await client.GetAsync(invoiceUrl + "?startingAfter=in_prior");
        var invoicePage = await invoiceResponse.Content.ReadFromJsonAsync<InvoicePage>();
        Assert.Equal(HttpStatusCode.BadRequest, invoiceInvalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invoiceRepeated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, invoiceResponse.StatusCode);
        Assert.Equal("no-store", invoiceResponse.Headers.CacheControl?.ToString());
        Assert.NotNull(invoicePage);
        Assert.Equal("in_test_1", Assert.Single(invoicePage.Invoices).Reference);
        Assert.Equal("sub_test_1", Assert.Single(invoicePage.Invoices).SubscriptionReference);
        Assert.Equal(gateway.CustomerReference, invoices.CustomerReference);
        Assert.Equal("in_prior", invoices.StartingAfter);
        Assert.Equal(1, invoices.Calls);

        await using var unauthorizedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway,
            overrides: settings, subscriptionReader: reader, invoiceReader: invoices);
        using var unauthorizedClient = Client(unauthorizedFactory);
        unauthorizedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var unauthorized = await unauthorizedClient.GetAsync(url);
        using var invoiceUnauthorized = await unauthorizedClient.GetAsync(invoiceUrl);
        using var itemsUnauthorized = await unauthorizedClient.GetAsync(url + "/sub_test_1/items");
        Assert.Equal(HttpStatusCode.NotFound, unauthorized.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, invoiceUnauthorized.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, itemsUnauthorized.StatusCode);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(1, invoices.Calls);
        Assert.Equal(2, reader.ItemCalls);
    }

    /// <summary>Keeps subscription queries disabled by default and rejects unsafe startup configuration.</summary>
    [Fact]
    public async Task Subscriptions_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var reader = new TestSubscriptionReader();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(), subscriptionReader: reader);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/subscriptions");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Equal(0, reader.Calls);

        var settings = new Dictionary<string, string?> { ["Billing:Subscriptions:Enabled"] = "true" };
        using var liveFactory = CreateFactory("Development", key, new TestAuthorizer(), stripeKey: "sk_live_not_a_real_key",
            overrides: settings, subscriptionReader: reader);
        Assert.Throws<InvalidOperationException>(() => liveFactory.CreateClient());
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), overrides: settings, subscriptionReader: reader);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), overrides: settings, subscriptionReader: reader);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Reads invoice payments only for an authorized payer and hides inaccessible invoices.</summary>
    [Fact]
    public async Task InvoicePayments_RequireAuthorityAndValidateCursor()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var reader = new TestInvoicePaymentReader();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway,
            overrides: new Dictionary<string, string?> { ["Billing:Invoices:Enabled"] = "true" })
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IInvoicePaymentReader>();
                services.AddSingleton<IInvoicePaymentReader>(reader);
            }));
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/invoices/in_test_1/payments";
        using var notReady = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        Assert.Equal(0, reader.Calls);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var invalid = await client.GetAsync(url + "?startingAfter=pi_bad");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var response = await client.GetAsync(url + "?startingAfter=inpay_prior");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var page = await response.Content.ReadFromJsonAsync<InvoicePaymentPage>();
        Assert.NotNull(page);
        Assert.Equal("pi_test_1", Assert.Single(page.Payments).PaymentReference);
        Assert.Equal("inpay_next", page.NextCursor);
        Assert.Equal(gateway.CustomerReference, reader.CustomerReference);
        Assert.Equal("inpay_prior", reader.StartingAfter);
        using var inaccessible = await client.GetAsync($"/v1/billing-accounts/{account.Id:D}/invoices/in_other/payments");
        Assert.Equal(HttpStatusCode.NotFound, inaccessible.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await using var deniedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway,
            overrides: new Dictionary<string, string?> { ["Billing:Invoices:Enabled"] = "true" })
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IInvoicePaymentReader>();
                services.AddSingleton<IInvoicePaymentReader>(reader);
            }));
        using var deniedClient = Client(deniedFactory);
        deniedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var denied = await deniedClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(2, reader.Calls);
    }

    /// <summary>Keeps invoice queries disabled by default and restricted to Development with a test key.</summary>
    [Fact]
    public async Task Invoices_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var reader = new TestInvoiceReader();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(), invoiceReader: reader);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/invoices");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        using var disabledPayments = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/invoices/in_test/payments");
        Assert.Equal(HttpStatusCode.NotFound, disabledPayments.StatusCode);
        Assert.Equal(0, reader.Calls);
        var settings = new Dictionary<string, string?> { ["Billing:Invoices:Enabled"] = "true" };
        using var liveFactory = CreateFactory("Development", key, new TestAuthorizer(), stripeKey: "sk_live_not_a_real_key",
            overrides: settings, invoiceReader: reader);
        Assert.Throws<InvalidOperationException>(() => liveFactory.CreateClient());
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), overrides: settings, invoiceReader: reader);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), overrides: settings, invoiceReader: reader);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Returns recorded refunds only to a currently authorized payer with a completed customer.</summary>
    [Fact]
    public async Task Refunds_RequireAuthorityAndRecordedCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var settings = new Dictionary<string, string?> { ["Billing:Refunds:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, overrides: settings);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/refunds";
        using var notReady = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);

        var reference = $"re_{Guid.NewGuid():N}";
        var eventId = $"evt_{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "refund.created", OccurredAt = now, ReceivedAt = now, Payload = "{}",
                ProcessingState = "processed", ProcessedAt = now
            });
            context.Set<RefundSnapshotRecord>().Add(new RefundSnapshotRecord
            {
                Reference = reference, BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                ChargeReference = "ch_test_1", PaymentIntentReference = "pi_test_1", Status = "succeeded", Currency = "usd",
                Amount = 500, CreatedAt = now, RefreshedAt = now, LastEventReference = eventId
            });
            await context.SaveChangesAsync();
        }
        using var invalid = await client.GetAsync(url + "?startingAfter=pi_bad");
        using var repeated = await client.GetAsync(url + "?startingAfter=re_a&startingAfter=re_b");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var response = await client.GetAsync(url);
        var page = await response.Content.ReadFromJsonAsync<RefundPage>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.NotNull(page);
        var item = Assert.Single(page.Refunds);
        Assert.Equal(reference, item.Reference);
        Assert.Equal("ch_test_1", item.ChargeReference);
        Assert.Equal("pi_test_1", item.PaymentIntentReference);
        Assert.Equal("succeeded", item.Status);
        Assert.Equal(500, item.Amount);
        Assert.Null(page.NextCursor);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await using var unauthorizedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        using var unauthorizedClient = Client(unauthorizedFactory);
        unauthorizedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var unauthorized = await unauthorizedClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, unauthorized.StatusCode);
    }

    /// <summary>Keeps refund snapshot queries opt-in and limited to Development with a test key.</summary>
    [Fact]
    public async Task Refunds_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer());
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/refunds");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        var settings = new Dictionary<string, string?> { ["Billing:Refunds:Enabled"] = "true" };
        using var liveFactory = CreateFactory("Development", key, new TestAuthorizer(), stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => liveFactory.CreateClient());
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), overrides: settings);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Returns recorded disputes only to a currently authorized payer with a completed customer.</summary>
    [Fact]
    public async Task Disputes_RequireAuthorityAndRecordedCustomer()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var settings = new Dictionary<string, string?> { ["Billing:Disputes:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, overrides: settings);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/disputes";
        using var notReady = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var reference = $"du_{Guid.NewGuid():N}";
        var eventId = $"evt_{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await using (var context = fixture.CreateContext())
        {
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "charge.dispute.created", OccurredAt = now, ReceivedAt = now, Payload = "{}",
                ProcessingState = "processed", ProcessedAt = now
            });
            context.Set<DisputeSnapshotRecord>().Add(new DisputeSnapshotRecord
            {
                Reference = reference, BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                ChargeReference = "ch_test_1", PaymentIntentReference = "pi_test_1", Status = "needs_response", Currency = "usd",
                Amount = 500, CreatedAt = now, EvidenceDueUnixSeconds = 0, RefreshedAt = now, LastEventReference = eventId
            });
            await context.SaveChangesAsync();
        }
        using var invalid = await client.GetAsync(url + "?startingAfter=re_bad");
        using var repeated = await client.GetAsync(url + "?startingAfter=du_a&startingAfter=du_b");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var response = await client.GetAsync(url);
        var page = await response.Content.ReadFromJsonAsync<DisputePage>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.NotNull(page);
        var item = Assert.Single(page.Disputes);
        Assert.Equal(reference, item.Reference);
        Assert.Equal("ch_test_1", item.ChargeReference);
        Assert.Equal("pi_test_1", item.PaymentIntentReference);
        Assert.Equal("needs_response", item.Status);
        Assert.Equal(500, item.Amount);
        Assert.Equal(0, item.EvidenceDueUnixSeconds);
        Assert.Null(page.NextCursor);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await using var deniedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        using var deniedClient = Client(deniedFactory);
        deniedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var denied = await deniedClient.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    /// <summary>Keeps dispute snapshot queries opt-in and limited to Development with a test key.</summary>
    [Fact]
    public async Task Disputes_RequireOptInAndTestMode()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer());
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.GetAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/disputes");
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        var settings = new Dictionary<string, string?> { ["Billing:Disputes:Enabled"] = "true" };
        using var liveFactory = CreateFactory("Development", key, new TestAuthorizer(), stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => liveFactory.CreateClient());
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), overrides: settings);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    /// <summary>Creates fresh restricted portal sessions only after the payer has a journaled customer.</summary>
    [Fact]
    public async Task PaymentMethodPortal_RequiresCustomerAndCreatesFreshSessions()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var gateway = new TestGateway();
        var settings = new Dictionary<string, string?>
        {
            ["Billing:Portal:Enabled"] = "true",
            ["Billing:Portal:Configuration"] = "bpc_test_1",
            ["Billing:Portal:ReturnUrl"] = "https://app.example.test/billing"
        };
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(authority), true, gateway, overrides: settings);
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        var url = $"/v1/billing-accounts/{account.Id:D}/payment-method-session";

        using var notReady = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);
        Assert.Equal(0, gateway.PortalCalls);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout",
            new { items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 1 } } });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        using var first = await client.PostAsync(url, null);
        using var second = await client.PostAsync(url, null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());
        Assert.Equal(2, gateway.PortalCalls);
        Assert.Equal(2, gateway.PortalOperations.Distinct().Count());
        Assert.Equal(gateway.CustomerReference, gateway.PortalCustomer);
        Assert.Equal("bpc_test_1", gateway.PortalConfiguration);
        Assert.Equal(new Uri("https://app.example.test/billing"), gateway.PortalReturnUrl);

        await using var unauthorizedFactory = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        using var unauthorizedClient = Client(unauthorizedFactory);
        unauthorizedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var unauthorized = await unauthorizedClient.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.NotFound, unauthorized.StatusCode);
        Assert.Equal(2, gateway.PortalCalls);

        await using (var context = fixture.CreateContext())
        {
            var stored = await context.BillingAccounts.SingleAsync(item => item.Id == account.Id);
            stored.CustomerReference = $"cus_{Guid.NewGuid():N}";
            await context.SaveChangesAsync();
        }
        using var inconsistent = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.InternalServerError, inconsistent.StatusCode);
        Assert.Equal(2, gateway.PortalCalls);
    }

    /// <summary>Keeps portal sessions disabled by default and rejects unsafe route combinations.</summary>
    [Fact]
    public async Task PaymentMethodPortal_RequiresOptInAndDevelopmentPayerRoutes()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var gateway = new TestGateway();
        await using var disabledFactory = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway);
        using var client = Client(disabledFactory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var disabled = await client.PostAsync($"/v1/billing-accounts/{Guid.NewGuid():D}/payment-method-session", null);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
        Assert.Equal(0, gateway.PortalCalls);

        var settings = new Dictionary<string, string?>
        {
            ["Billing:Portal:Enabled"] = "true",
            ["Billing:Portal:Configuration"] = "bpc_test_1",
            ["Billing:Portal:ReturnUrl"] = "https://app.example.test/billing"
        };
        using var productionFactory = CreateFactory("Production", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => productionFactory.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccountsFactory = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccountsFactory.CreateClient());
    }

    /// <summary>Rejects portal configurations and credentials that are not suitable for test use.</summary>
    [Theory]
    [InlineData("Billing:Stripe:SecretKey", "sk_live_not_a_real_key", true)]
    [InlineData("Billing:Stripe:SecretKey", "sk_test_", true)]
    [InlineData("Billing:Stripe:SecretKey", "sk_test_invalid key", true)]
    [InlineData("Billing:Portal:ReturnUrl", "http://app.example.test/billing", false)]
    [InlineData("Billing:Portal:Configuration", "bad", false)]
    [InlineData("Billing:Portal:Configuration", "bpc_", false)]
    [InlineData("Billing:Portal:Configuration", "bpc_test invalid", false)]
    public void PaymentMethodPortal_RejectsUnsafeConfiguration(string setting, string value, bool invalidOperation)
    {
        using var rsa = RSA.Create(2048);
        var settings = new Dictionary<string, string?>
        {
            ["Billing:Portal:Enabled"] = "true",
            ["Billing:Portal:Configuration"] = "bpc_test_1",
            ["Billing:Portal:ReturnUrl"] = "https://app.example.test/billing"
        };
        settings[setting] = value;
        using var factory = CreateFactory("Development", new RsaSecurityKey(rsa), new TestAuthorizer(), gateway: new TestGateway(), overrides: settings);
        if (invalidOperation)
            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        else
            Assert.Throws<ArgumentException>(() => factory.CreateClient());
    }

    /// <summary>Does not mutate payer state over an insecure request.</summary>
    [Fact]
    public async Task Accounts_RequireHttps()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var organizationId = Guid.NewGuid();
        await using var factory = CreateFactory("Development", key, new TestAuthorizer(organizationId));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));

        using var response = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId });

        Assert.False(response.IsSuccessStatusCode);
        await using var context = fixture.CreateContext();
        Assert.False(await context.BillingOrganizations.AnyAsync(item => item.OrganizationId == organizationId));
    }

    /// <summary>Rejects attempts to enable the incomplete payer endpoints in production.</summary>
    [Fact]
    public void Accounts_CannotBeEnabledInProduction()
    {
        using var rsa = RSA.Create(2048);
        using var factory = CreateFactory("Production", new RsaSecurityKey(rsa), new TestAuthorizer());

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    /// <summary>Authorizes the original and desired allocations before a fenced submission and every replay.</summary>
    [Fact]
    public async Task ChangeSubmission_PreflightsAndReauthorizesExactReplay()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        var gateway = new TestGateway { CheckoutPrefix = $"cs_test_{Guid.NewGuid():N}" };
        var session = $"{gateway.CheckoutPrefix}1";
        var subscription = $"sub_{Guid.NewGuid():N}";
        var subscriptions = new TestSubscriptionReader { SubscriptionReference = subscription,
            ItemsPage = new SubscriptionItemPage([new SubscriptionItemView("si_test_1", "price_reports", 2, null, null)], null, false) };
        var validator = new TestPriceValidator();
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, subscriptionReader: subscriptions, priceValidator: validator);
        using var client = Client(factory);
        var token = Token(key);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new
        {
            items = new[] { new { organizationId = authority, moduleCode = "reports", seats = 2 } }
        });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        await using (var context = fixture.CreateContext())
        {
            var operation = await context.Set<ExternalOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Checkout);
            var eventId = $"evt_{Guid.NewGuid():N}";
            var now = DateTimeOffset.UtcNow;
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "checkout.session.completed", OccurredAt = now, ReceivedAt = now,
                Payload = "{}", ProcessingState = "processed", ProcessedAt = now
            });
            context.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
            {
                SessionReference = session, BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                SubscriptionReference = subscription, OperationId = operation.OperationId, RequestData = operation.RequestData,
                RefreshedAt = now, LastEventReference = eventId, PaymentStatus = "unpaid"
            });
            await context.SaveChangesAsync();
        }
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var customers = services.GetRequiredService<BillingCustomerAccess>();
        var preparation = new SubscriptionChangePreparationService(customers, services.GetRequiredService<CheckoutProposalService>(),
            services.GetRequiredService<ICheckoutComparisonReader>(), services.GetRequiredService<ISubscriptionReader>(),
            services.GetRequiredService<ICheckoutPriceValidator>(), services.GetRequiredService<CheckoutCatalog>());
        var journal = services.GetRequiredService<ISubscriptionChangeJournal>();
        var submitter = new RecordingChangeSubmitter();
        var coordinator = new SubscriptionChangeSubmissionCoordinator(services.GetRequiredService<ICheckoutCompletionReader>(), journal, submitter);
        var submission = new AuthorizedSubscriptionChangeSubmission(customers, preparation,
            services.GetRequiredService<SubscriptionChangeStatusService>(), journal, coordinator);
        var changeId = Guid.NewGuid();
        ModulePurchase[] desired = [new(authority, "reports", 2), new(target, "reports", 1)];
        authorizer.DeniedOrganizations.Add(authority);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(target);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId,
            [new ModulePurchase(Guid.NewGuid(), "reports", 1)], token, CancellationToken.None));
        Assert.Null(await submission.SubmitAsync(account.Id, "cs_test_missing", changeId, desired, token, CancellationToken.None));
        subscriptions.ItemsPage = subscriptions.ItemsPage with { Items = [new SubscriptionItemView("si_test_1", "price_reports", 3, null, null)] };
        await Assert.ThrowsAsync<SubscriptionChangePreviewUnavailableException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        subscriptions.ItemsPage = subscriptions.ItemsPage with { Items = [new SubscriptionItemView("si_test_1", "price_reports", 2, null, null)] };
        validator.Fail = true;
        await Assert.ThrowsAsync<CheckoutPriceConfigurationException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        Assert.Equal(0, submitter.Calls);
        Assert.Null(await journal.FindAsync(account.Id, changeId, CancellationToken.None));
        validator.Fail = false;
        validator.OnValidate = () => authorizer.DeniedOrganizations.Add(target);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        validator.OnValidate = () => authorizer.DeniedOrganizations.Add(authority);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        validator.OnValidate = () =>
        {
            using var context = fixture.CreateContext();
            var completion = context.Set<CheckoutCompletionRecord>().Single(item => item.SessionReference == session);
            completion.SubscriptionReference = $"sub_{Guid.NewGuid():N}";
            context.SaveChanges();
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        validator.OnValidate = null;
        await using (var context = fixture.CreateContext())
        {
            var completion = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            completion.SubscriptionReference = subscription;
            await context.SaveChangesAsync();
        }
        string originalRequest;
        await using (var context = fixture.CreateContext())
            originalRequest = (await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session)).RequestData;
        var originalOrganization = authority.ToString("D");
        Assert.Contains(originalOrganization, originalRequest);
        validator.OnValidate = () =>
        {
            using var context = fixture.CreateContext();
            var completion = context.Set<CheckoutCompletionRecord>().Single(item => item.SessionReference == session);
            completion.RequestData = originalRequest.Replace(originalOrganization, target.ToString("D"), StringComparison.Ordinal);
            context.SaveChanges();
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        await using (var context = fixture.CreateContext())
        {
            var completion = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            completion.RequestData = originalRequest;
            await context.SaveChangesAsync();
        }
        const string originalPrice = "price_reports";
        Assert.Contains(originalPrice, originalRequest);
        validator.OnValidate = () =>
        {
            using var context = fixture.CreateContext();
            var completion = context.Set<CheckoutCompletionRecord>().Single(item => item.SessionReference == session);
            completion.RequestData = originalRequest.Replace(originalPrice, "price_changed", StringComparison.Ordinal);
            context.SaveChanges();
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        validator.OnValidate = null;
        await using (var context = fixture.CreateContext())
        {
            var completion = await context.Set<CheckoutCompletionRecord>().SingleAsync(item => item.SessionReference == session);
            completion.RequestData = originalRequest;
            await context.SaveChangesAsync();
        }
        Assert.Equal(0, submitter.Calls);
        Assert.Null(await journal.FindAsync(account.Id, changeId, CancellationToken.None));
        submitter.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        var firstRequest = submitter.Request!.CanonicalData;
        await using (var context = fixture.CreateContext())
        {
            var operation = await context.Set<SubscriptionChangeOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id && item.OperationId == changeId);
            operation.LeaseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await context.SaveChangesAsync();
        }
        submitter.Fail = false;
        authorizer.DeniedOrganizations.Add(target);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        subscriptions.ItemsPage = subscriptions.ItemsPage with { HasPendingUpdate = true, PendingUpdateExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        validator.Fail = true;
        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, await submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        Assert.Equal(2, submitter.Calls);
        Assert.Equal(firstRequest, submitter.Request!.CanonicalData);
        Assert.Equal(3, Assert.Single(submitter.Request!.Items).Quantity);
        Assert.Equal(SubscriptionChangeClaimStatus.Submitted, await submission.SubmitAsync(account.Id, session, changeId, desired.Reverse(), token, CancellationToken.None));
        Assert.Equal(2, submitter.Calls);
        Assert.Equal(SubscriptionChangeClaimStatus.Conflict, await submission.SubmitAsync(account.Id, session, changeId,
            [new ModulePurchase(authority, "reports", 2), new ModulePurchase(target, "reports", 2)], token, CancellationToken.None));
        authorizer.DeniedOrganizations.Add(target);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        authorizer.DeniedOrganizations.Clear();
        authorizer.DeniedOrganizations.Add(authority);
        await Assert.ThrowsAsync<BillingAccountAccessException>(() => submission.SubmitAsync(account.Id, session, changeId, desired, token, CancellationToken.None));
        Assert.Equal(2, submitter.Calls);
    }

    /// <summary>Assigns only active users after checking payer and every proposed organization.</summary>
    [Fact]
    public async Task SeatAssignments_CheckAuthorityMembershipCapacityAndRemoval()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var authority = Guid.NewGuid();
        var target = Guid.NewGuid();
        var user = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var authorizer = new TestAuthorizer(authority, target);
        var members = new TestMemberVerifier { MembershipId = membershipId };
        var gateway = new TestGateway { CheckoutPrefix = $"cs_test_{Guid.NewGuid():N}" };
        var session = $"{gateway.CheckoutPrefix}1";
        var settings = new Dictionary<string, string?> { ["Billing:SeatAssignments:Enabled"] = "true" };
        await using var factory = CreateFactory("Development", key, authorizer, true, gateway, overrides: settings)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOrganizationMemberVerifier>();
                services.AddSingleton<IOrganizationMemberVerifier>(members);
            }));
        using var client = Client(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var create = await client.PostAsJsonAsync("/v1/billing-accounts", new { organizationId = authority });
        var account = await create.Content.ReadFromJsonAsync<BillingAccount>();
        Assert.NotNull(account);
        using var link = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/organizations", new { organizationId = target });
        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var checkout = await client.PostAsJsonAsync($"/v1/billing-accounts/{account.Id:D}/checkout", new
        {
            items = new[] { new { organizationId = target, moduleCode = "reports", seats = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        await using (var context = fixture.CreateContext())
        {
            var operation = await context.Set<ExternalOperationRecord>().SingleAsync(item => item.BillingAccountId == account.Id && item.Kind == (int)ExternalOperationKind.Checkout);
            var eventId = $"evt_{Guid.NewGuid():N}";
            var now = DateTimeOffset.UtcNow;
            context.Set<StripeWebhookRecord>().Add(new StripeWebhookRecord
            {
                Reference = eventId, EventType = "checkout.session.completed", OccurredAt = now, ReceivedAt = now,
                Payload = "{}", ProcessingState = "processed", ProcessedAt = now
            });
            context.Set<CheckoutCompletionRecord>().Add(new CheckoutCompletionRecord
            {
                SessionReference = session, BillingAccountId = account.Id, CustomerReference = gateway.CustomerReference,
                SubscriptionReference = $"sub_{Guid.NewGuid():N}", OperationId = operation.OperationId, RequestData = operation.RequestData,
                RefreshedAt = now, LastEventReference = eventId, PaymentStatus = "unpaid"
            });
            await context.SaveChangesAsync();
        }
        var path = $"/v1/billing-accounts/{account.Id:D}/checkout/completions/{session}/assignments";
        var query = $"?organizationId={target:D}&moduleCode=reports";
        members.Allowed = false;
        using var inactive = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NotFound, inactive.StatusCode);
        Assert.Equal("no-store", inactive.Headers.CacheControl?.ToString());
        members.Allowed = true;
        members.OnActiveMembershipLookup = () => authorizer.DeniedOrganizations.Add(target);
        using var revokedDuringLookup = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NotFound, revokedDuringLookup.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        members.OnActiveMembershipLookup = () => members.MembershipId = Guid.NewGuid();
        using var replacedDuringLookup = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NotFound, replacedDuringLookup.StatusCode);
        members.MembershipId = membershipId;
        members.OnActiveMembershipLookup = () => members.Allowed = false;
        using var removedDuringLookup = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NotFound, removedDuringLookup.StatusCode);
        members.Allowed = true;
        members.OnActiveMembershipLookup = () => members.ActiveMembershipLookupUnavailable = true;
        using var unavailableDuringLookup = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableDuringLookup.StatusCode);
        members.ActiveMembershipLookupUnavailable = false;
        members.OnActiveMembershipLookup = null;
        members.MembershipId = membershipId;
        await using (var context = fixture.CreateContext())
            Assert.False(await context.Set<SeatAssignmentRecord>().AnyAsync(item => item.SessionReference == session));
        using var assign = await client.PutAsync($"{path}/{user:D}{query}", null);
        using var replay = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NoContent, assign.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        await using (var context = fixture.CreateContext())
            Assert.Equal(membershipId, (await context.Set<SeatAssignmentRecord>().SingleAsync(item => item.SessionReference == session)).MembershipId);
        members.OnActiveMembershipLookup = () => members.MembershipId = Guid.NewGuid();
        using var rejectedRebind = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NotFound, rejectedRebind.StatusCode);
        await using (var context = fixture.CreateContext())
            Assert.Equal(membershipId, (await context.Set<SeatAssignmentRecord>().SingleAsync(item => item.SessionReference == session)).MembershipId);
        members.OnActiveMembershipLookup = null;
        members.MembershipId = Guid.NewGuid();
        using var rebind = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NoContent, rebind.StatusCode);
        await using (var context = fixture.CreateContext())
            Assert.Equal(members.MembershipId, (await context.Set<SeatAssignmentRecord>().SingleAsync(item => item.SessionReference == session)).MembershipId);
        using var full = await client.PutAsync($"{path}/{Guid.NewGuid():D}{query}", null);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        using var list = await client.GetAsync(path + query);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        Assert.Equal(user, Assert.Single((await list.Content.ReadFromJsonAsync<SeatAssignmentPage>())!.UserIds));
        var reconcilePath = $"{path}/reconcile{query}";
        members.ExistingMemberships[user] = members.MembershipId!.Value;
        using var retained = await client.PostAsync(reconcilePath, null);
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        Assert.Equal("no-store", retained.Headers.CacheControl?.ToString());
        Assert.Equal(0, (await retained.Content.ReadFromJsonAsync<SeatMembershipReconciliation>())!.Removed);
        members.MembershipLookupUnavailable = true;
        using var unavailable = await client.PostAsync(reconcilePath, null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        members.MembershipLookupUnavailable = false;
        members.ExistingMemberships.Clear();
        members.OnMembershipLookup = () => authorizer.DeniedOrganizations.Add(target);
        using var revoked = await client.PostAsync(reconcilePath, null);
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        members.OnMembershipLookup = null;
        authorizer.DeniedOrganizations.Clear();
        using var stillAssigned = await client.GetAsync(path + query);
        Assert.Equal(user, Assert.Single((await stillAssigned.Content.ReadFromJsonAsync<SeatAssignmentPage>())!.UserIds));
        members.ExistingMemberships[user] = Guid.NewGuid();
        using var reconciled = await client.PostAsync(reconcilePath, null);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal(1, (await reconciled.Content.ReadFromJsonAsync<SeatMembershipReconciliation>())!.Removed);
        using var reassigned = await client.PutAsync($"{path}/{user:D}{query}", null);
        Assert.Equal(HttpStatusCode.NoContent, reassigned.StatusCode);
        members.ExistingMemberships.Clear();
        using var removedAbsent = await client.PostAsync(reconcilePath, null);
        Assert.Equal(1, (await removedAbsent.Content.ReadFromJsonAsync<SeatMembershipReconciliation>())!.Removed);
        using var replayCleanup = await client.PostAsync(reconcilePath, null);
        Assert.Equal(0, (await replayCleanup.Content.ReadFromJsonAsync<SeatMembershipReconciliation>())!.Removed);
        authorizer.DeniedOrganizations.Add(target);
        using var denied = await client.GetAsync(path + query);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        authorizer.DeniedOrganizations.Clear();
        members.Allowed = false;
        using var remove = await client.DeleteAsync($"{path}/{user:D}{query}");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        using var invalid = await client.GetAsync($"{path}?organizationId={Guid.Empty:D}&moduleCode=reports");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, includeMfa: false));
        using var noMfa = await client.GetAsync(path + query);
        Assert.Equal(HttpStatusCode.Forbidden, noMfa.StatusCode);
    }

    /// <summary>Requires explicit Development payer and Checkout configuration for assignment routes.</summary>
    [Fact]
    public async Task SeatAssignments_RequireOptInAndDevelopmentDependencies()
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var gateway = new TestGateway();
        var path = $"/v1/billing-accounts/{Guid.NewGuid():D}/checkout/completions/cs_test_1/assignments?organizationId={Guid.NewGuid():D}&moduleCode=reports";
        await using var disabled = CreateFactory("Development", key, new TestAuthorizer(), true, gateway);
        using var client = Client(disabled);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(key));
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var settings = new Dictionary<string, string?> { ["Billing:SeatAssignments:Enabled"] = "true" };
        using var missingCheckout = CreateFactory("Development", key, new TestAuthorizer(), gateway: gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingCheckout.CreateClient());
        using var production = CreateFactory("Production", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => production.CreateClient());
        using var live = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, stripeKey: "sk_live_not_a_real_key", overrides: settings);
        Assert.Throws<InvalidOperationException>(() => live.CreateClient());
        settings["Billing:Accounts:Enabled"] = "false";
        using var missingAccounts = CreateFactory("Development", key, new TestAuthorizer(), true, gateway, overrides: settings);
        Assert.Throws<InvalidOperationException>(() => missingAccounts.CreateClient());
    }

    private WebApplicationFactory<Program> CreateFactory(string environment, SecurityKey key, TestAuthorizer authorizer,
        bool checkoutEnabled = false, IPaymentGateway? gateway = null, string stripeKey = "sk_test_fake",
        IReadOnlyDictionary<string, string?>? overrides = null, ISubscriptionReader? subscriptionReader = null,
        IInvoiceReader? invoiceReader = null, ICheckoutStatusSource? checkoutStatusSource = null, ICheckoutPriceValidator? priceValidator = null,
        ISubscriptionCancellationGateway? cancellationGateway = null, IPaymentIntentReader? paymentIntentReader = null,
        ISubscriptionChangeInvoiceSource? changeInvoiceSource = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Billing:Accounts:Enabled"] = "true",
                    ["Billing:Identity:Authority"] = Issuer,
                    ["Billing:Identity:Audience"] = Audience,
                    ["Billing:Identity:Origin"] = "https://identity.example.test/",
                    ["Billing:Identity:MfaClaimNamespace"] = ClaimNamespace,
                    ["Billing:Identity:AllowedClients:0"] = "test-client",
                    ["Billing:Checkout:Enabled"] = checkoutEnabled ? "true" : "false",
                    ["Billing:Checkout:SuccessUrl"] = "https://app.example.test/success?session_id={CHECKOUT_SESSION_ID}",
                    ["Billing:Checkout:CancelUrl"] = "https://app.example.test/cancel",
                    ["Billing:Checkout:Prices:reports"] = "price_reports",
                    ["Billing:Checkout:Prices:dashboard"] = "price_dashboard",
                    ["Billing:Stripe:SecretKey"] = stripeKey,
                    ["ConnectionStrings:Billing"] = fixture.ConnectionString
                });
                if (overrides is not null)
                    configuration.AddInMemoryCollection(overrides);
            });
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IOrganizationBillingAuthorizer>();
                services.AddSingleton<IOrganizationBillingAuthorizer>(authorizer);
                if (gateway is not null)
                {
                    services.RemoveAll<IPaymentGateway>();
                    services.AddSingleton(gateway);
                    services.RemoveAll<ICheckoutPriceValidator>();
                    services.AddSingleton<ICheckoutPriceValidator>(priceValidator ?? new TestPriceValidator());
                }
                if (subscriptionReader is not null)
                {
                    services.RemoveAll<ISubscriptionReader>();
                    services.AddSingleton(subscriptionReader);
                }
                if (invoiceReader is not null)
                {
                    services.RemoveAll<IInvoiceReader>();
                    services.AddSingleton(invoiceReader);
                }
                if (changeInvoiceSource is not null)
                {
                    services.RemoveAll<ISubscriptionChangeInvoiceSource>();
                    services.AddSingleton(changeInvoiceSource);
                }
                if (paymentIntentReader is not null)
                {
                    services.RemoveAll<IPaymentIntentReader>();
                    services.AddSingleton(paymentIntentReader);
                }
                if (checkoutStatusSource is not null)
                {
                    services.RemoveAll<ICheckoutStatusSource>();
                    services.AddSingleton(checkoutStatusSource);
                }
                if (cancellationGateway is not null)
                {
                    services.RemoveAll<ISubscriptionCancellationGateway>();
                    services.AddSingleton(cancellationGateway);
                }
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                    metadata.SigningKeys.Add(key);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                });
            });
        });

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    private static string Token(SecurityKey key, string audience = Audience, DateTime? expires = null, bool includeMfa = true,
        DateTimeOffset? mfaAt = null, string clientId = "test-client", string subject = "test-user")
    {
        var claims = new List<Claim> { new("sub", subject), new("azp", clientId) };
        if (includeMfa)
        {
            claims.Add(new Claim(ClaimNamespace + "mfa_at", (mfaAt ?? DateTimeOffset.UtcNow.AddSeconds(-1)).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)));
            claims.Add(new Claim(ClaimNamespace + "mfa_factor", "otp"));
        }

        var token = new JwtSecurityToken(Issuer, audience, claims,
            DateTime.UtcNow.AddMinutes(-10), expires ?? DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class TestReplacementValidator : ICheckoutReplacementValidator
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public Task EnsureReplaceableAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            return Task.CompletedTask;
        }
    }

    private sealed class TestInvoicePaymentReader : IInvoicePaymentReader
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string? StartingAfter { get; private set; }
        public Task<InvoicePaymentPage> ListAsync(string customerReference, string invoiceReference, string? startingAfter, CancellationToken cancellationToken)
        {
            Calls++;
            if (invoiceReference == "in_other")
                throw new InvoiceAccessException();
            CustomerReference = customerReference;
            StartingAfter = startingAfter;
            return Task.FromResult(new InvoicePaymentPage([new InvoicePaymentView("inpay_test_1", "paid", "usd", 1000, 1000,
                "payment_intent", "pi_test_1", DateTimeOffset.UnixEpoch)], "inpay_next"));
        }
    }

    private sealed class TestCheckoutStatusSource : ICheckoutStatusSource
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }

        public Task<CheckoutSessionStatus> GetAsync(string reference, string customerReference, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            return Task.FromResult(new CheckoutSessionStatus(reference, "complete", "paid", "sub_test_1"));
        }
    }

    private sealed class TestPriceValidator : ICheckoutPriceValidator
    {
        public int Calls { get; private set; }
        public bool Fail { get; set; }
        public bool Block { get; set; }
        public Action? OnValidate { get; set; }
        public IReadOnlyCollection<string> LastPrices { get; private set; } = [];
        public bool LastTokenCanBeCanceled { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public async Task ValidateAsync(IReadOnlyCollection<string> priceReferences, CancellationToken cancellationToken)
        {
            Calls++;
            LastPrices = priceReferences.ToArray();
            LastTokenCanBeCanceled = cancellationToken.CanBeCanceled;
            LastToken = cancellationToken;
            if (Fail)
                throw new CheckoutPriceConfigurationException();
            if (Block)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            OnValidate?.Invoke();
        }
    }

    private sealed class RecordingChangeSubmitter : ISubscriptionChangeSubmitter
    {
        public int Calls { get; private set; }
        public bool Fail { get; set; }
        public StripeSubscriptionChangeSubmission? Request { get; private set; }

        public Task<SubscriptionChangeAcknowledgement> SubmitAsync(StripeSubscriptionChangeSubmission request, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            if (Fail)
                throw new InvalidOperationException("Provider submission failed.");
            return Task.FromResult(new SubscriptionChangeAcknowledgement(false, null, false, null));
        }
    }

    private sealed class TestMemberVerifier : IOrganizationMemberVerifier
    {
        public bool Allowed { get; set; }
        public Guid? MembershipId { get; set; }
        public Dictionary<Guid, Guid> ExistingMemberships { get; } = [];
        public bool MembershipLookupUnavailable { get; set; }
        public bool ActiveMembershipLookupUnavailable { get; set; }
        public Action? OnMembershipLookup { get; set; }
        public Action? OnActiveMembershipLookup { get; set; }
        public Task<Guid?> FindActiveMembershipIdAsync(Guid organizationId, Guid userId, string accessToken, CancellationToken cancellationToken)
        {
            if (ActiveMembershipLookupUnavailable)
                throw new HttpRequestException("Identity unavailable.");
            var membershipId = Allowed ? MembershipId ?? userId : (Guid?)null;
            OnActiveMembershipLookup?.Invoke();
            return Task.FromResult(membershipId);
        }

        public Task<IReadOnlyDictionary<Guid, Guid>> FindExistingMembershipIdsAsync(Guid organizationId, IReadOnlyList<Guid> userIds,
            string accessToken, CancellationToken cancellationToken)
        {
            if (MembershipLookupUnavailable)
                throw new HttpRequestException("Identity unavailable.");
            OnMembershipLookup?.Invoke();
            IReadOnlyDictionary<Guid, Guid> result = ExistingMemberships.Where(item => userIds.Contains(item.Key))
                .ToDictionary(item => item.Key, item => item.Value);
            return Task.FromResult(result);
        }
    }

    private sealed class TestAuthorizer(params Guid[] allowed) : IOrganizationBillingAuthorizer
    {
        public List<string> SeenTokens { get; } = [];
        public bool Deny { get; set; }
        public HashSet<Guid> DeniedOrganizations { get; } = [];

        public Task<bool> IsOwnerWithTenantAccessAsync(Guid organizationId, string accessToken, CancellationToken cancellationToken)
        {
            SeenTokens.Add(accessToken);
            return Task.FromResult(!Deny && !DeniedOrganizations.Contains(organizationId) && allowed.Contains(organizationId));
        }
    }

    private sealed class TestPaymentIntentReader : IPaymentIntentReader
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string? StartingAfter { get; private set; }

        public Task<PaymentIntentPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            StartingAfter = startingAfter;
            return Task.FromResult(new PaymentIntentPage([new PaymentIntentView("pi_test_1", "succeeded", "usd", 1200, 1200,
                DateTimeOffset.FromUnixTimeSeconds(1700000000))], null));
        }
    }

    private sealed class TestChangePreviewSource : ISubscriptionChangePreviewSource
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string? SubscriptionReference { get; private set; }
        public IReadOnlyList<SubscriptionChangeItem> Items { get; private set; } = [];
        public CancellationToken LastToken { get; private set; }

        public Task<SubscriptionChangePreview> PreviewAsync(string customerReference, string subscriptionReference,
            IReadOnlyList<SubscriptionChangeItem> items, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            SubscriptionReference = subscriptionReference;
            Items = items.ToArray();
            LastToken = cancellationToken;
            return Task.FromResult(new SubscriptionChangePreview(subscriptionReference, "usd", 1200, 1200, DateTimeOffset.UtcNow));
        }
    }

    private sealed class TestSubscriptionReader : ISubscriptionReader
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string SubscriptionReference { get; init; } = "sub_test_1";
        public string? ItemCustomerReference { get; private set; }
        public string? ItemSubscriptionReference { get; private set; }
        public string? StartingAfter { get; private set; }
        public int ItemCalls { get; private set; }
        public bool BlockItemReads { get; set; }
        public string? ItemCursor { get; private set; }
        public CancellationToken LastItemToken { get; private set; }
        public SubscriptionItemPage ItemsPage { get; set; } = new([new SubscriptionItemView("si_test_1", "price_reports", 2, null, null)], null);

        public Task<SubscriptionPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            StartingAfter = startingAfter;
            return Task.FromResult(new SubscriptionPage(
                [new SubscriptionView("sub_test_1", "active", false, null, null, null, [new SubscriptionItemView("si_test_1", "price_reports", 2, null, null)], false)], null));
        }

        public async Task<SubscriptionItemPage> ListItemsAsync(string customerReference, string subscriptionReference, string? startingAfter,
            CancellationToken cancellationToken)
        {
            ItemCalls++;
            ItemCursor = startingAfter;
            ItemCustomerReference = customerReference;
            ItemSubscriptionReference = subscriptionReference;
            LastItemToken = cancellationToken;
            if (subscriptionReference != SubscriptionReference)
                throw new SubscriptionAccessException();
            if (BlockItemReads)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ItemsPage;
        }
    }

    private sealed class TestSubscriptionChangeInvoiceSource : ISubscriptionChangeInvoiceSource
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string? SubscriptionReference { get; private set; }
        public string? InvoiceReference { get; private set; }
        public Func<Task>? OnRead { get; set; }

        public async Task<SubscriptionChangeInvoice> GetAsync(string customerReference, string subscriptionReference, string invoiceReference,
            CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            SubscriptionReference = subscriptionReference;
            InvoiceReference = invoiceReference;
            if (OnRead is not null)
                await OnRead();
            return new SubscriptionChangeInvoice("open", new Uri("https://invoice.stripe.com/test"));
        }
    }

    private sealed class TestInvoiceReader : IInvoiceReader
    {
        public int Calls { get; private set; }
        public string? CustomerReference { get; private set; }
        public string? StartingAfter { get; private set; }

        public Task<InvoicePage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken)
        {
            Calls++;
            CustomerReference = customerReference;
            StartingAfter = startingAfter;
            return Task.FromResult(new InvoicePage(
                [new InvoiceView("in_test_1", "INV-1", "open", "usd", 1000, 0, DateTimeOffset.UnixEpoch, null, "sub_test_1")], null));
        }
    }

    private sealed class TestCancellationGateway : ISubscriptionCancellationGateway
    {
        public int Calls { get; private set; }
        public string? Customer { get; private set; }
        public string? Subscription { get; private set; }
        public string? Configuration { get; private set; }

        public Task<HostedSession> CreateAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
            string configurationReference, Uri returnUrl, CancellationToken cancellationToken)
        {
            Calls++;
            if (subscriptionReference == "sub_terminal")
                throw new SubscriptionCancellationUnavailableException();
            if (subscriptionReference == "sub_unsafe")
                throw new CancellationPortalConfigurationException();
            if (subscriptionReference != "sub_test_1")
                throw new SubscriptionAccessException();
            Customer = customerReference;
            Subscription = subscriptionReference;
            Configuration = configurationReference;
            return Task.FromResult(new HostedSession("bps_test_cancel", new Uri("https://billing.stripe.com/p/session/test")));
        }
    }

    private sealed class TestGateway : IPaymentGateway
    {
        public string CustomerReference { get; } = $"cus_{Guid.NewGuid():N}";
        public string CheckoutPrefix { get; init; } = "cs_test_";
        public int CustomerCalls { get; private set; }
        public int CheckoutCalls { get; private set; }
        public int PortalCalls { get; private set; }
        public List<Guid> PortalOperations { get; } = [];
        public string? PortalCustomer { get; private set; }
        public string? PortalConfiguration { get; private set; }
        public Uri? PortalReturnUrl { get; private set; }
        public bool FailCustomer { get; init; }
        public bool TimeoutCustomer { get; init; }
        public bool TimeoutCheckout { get; set; }
        public CheckoutRequest? LastCheckout { get; private set; }

        public Task<string> CreateCustomerAsync(Guid billingAccountId, Guid operationId, CancellationToken cancellationToken)
        {
            CustomerCalls++;
            if (FailCustomer)
                throw new Stripe.StripeException("Test provider failure.");
            if (TimeoutCustomer)
                throw new OperationCanceledException("Test provider timeout.");
            return Task.FromResult(CustomerReference);
        }

        public Task<HostedSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
        {
            CheckoutCalls++;
            LastCheckout = request;
            if (TimeoutCheckout)
                throw new OperationCanceledException("Test provider timeout.");
            return Task.FromResult(new HostedSession($"{CheckoutPrefix}{CheckoutCalls}", new Uri("https://checkout.stripe.com/c/pay/test")));
        }

        public Task<HostedSession> CreatePortalAsync(Guid billingAccountId, Guid operationId, string customerReference,
            string portalConfigurationReference, Uri returnUrl, CancellationToken cancellationToken)
        {
            PortalCalls++;
            PortalOperations.Add(operationId);
            PortalCustomer = customerReference;
            PortalConfiguration = portalConfigurationReference;
            PortalReturnUrl = returnUrl;
            return Task.FromResult(new HostedSession("bps_test_1", new Uri("https://billing.stripe.com/p/session/test")));
        }
    }
}
