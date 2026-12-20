using System.Text.Json;
using Billing.Application.Payments;
using Stripe;
using static Billing.Infrastructure.Payments.StripeOperationHelpers;

namespace Billing.Infrastructure.Payments;

/// <summary>Captures the immutable, canonical parameters for a future journaled change submission.</summary>
/// <remarks>Creating a request does not authorize or submit it. Canonical data covers provider parameters only;
/// the journal must also retain organization allocations and other reconciliation context.
/// The canonical data is sensitive operational data. A correlation marker does not establish payment or application.</remarks>
internal sealed class StripeSubscriptionChangeSubmission
{
    /// <summary>The provider payment behavior bound to each submission.</summary>
    internal const string PaymentBehavior = "pending_if_incomplete";
    /// <summary>The provider proration behavior bound to each submission.</summary>
    internal const string ProrationBehavior = "always_invoice";
    /// <summary>The Stripe metadata key used to correlate newer submissions.</summary>
    internal const string OperationMarkerKey = "billing_change_operation";

    /// <summary>Creates a deterministic submission from server-resolved changes.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <param name="customerReference">The journaled customer.</param>
    /// <param name="subscriptionReference">The recorded subscription.</param>
    /// <param name="items">The complete provider item modifications.</param>
    internal StripeSubscriptionChangeSubmission(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
        IEnumerable<SubscriptionChangeItem> items)
        : this(accountId, operationId, customerReference, subscriptionReference, items, 2)
    {
    }

    private StripeSubscriptionChangeSubmission(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
        IEnumerable<SubscriptionChangeItem> items, int version)
    {
        ValidateIdentifiers(accountId, operationId);
        if (version is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(version));
        if (customerReference is null || !ProviderCursor.IsValid(customerReference, "cus_") ||
            subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("Valid customer and subscription identifiers are required.");
        ArgumentNullException.ThrowIfNull(items);
        var changes = items.Take(21).ToArray();
        if (changes.Length is 0 or > 20 || changes.Any(item => item is null ||
            (item.Deleted && (item.ItemReference is null || item.PriceReference is not null || item.Quantity is not null)) ||
            (!item.Deleted && ((item.ItemReference is null) == (item.PriceReference is null) || item.Quantity is null or <= 0)) ||
            !SubscriptionQueryService.IsValidItemCursor(item.ItemReference) || !ProviderCursor.IsValid(item.PriceReference, "price_")) ||
            changes.Where(item => item.ItemReference is not null).Select(item => item.ItemReference).Distinct(StringComparer.Ordinal).Count() !=
                changes.Count(item => item.ItemReference is not null) ||
            changes.Where(item => item.PriceReference is not null).Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).Count() !=
                changes.Count(item => item.PriceReference is not null))
            throw new ArgumentException("Valid, distinct, bounded subscription item modifications are required.", nameof(items));

        AccountId = accountId;
        OperationId = operationId;
        CustomerReference = customerReference;
        SubscriptionReference = subscriptionReference;
        Version = version;
        Items = SubscriptionChangeItemPlanner.Order(changes);
        OperationMarker = version == 2 ? $"{accountId:N}:{operationId:N}" : null;
        CanonicalData = version == 1 ? JsonSerializer.Serialize(new
        {
            version = 1,
            accountId,
            operationId,
            customerReference,
            subscriptionReference,
            paymentBehavior = PaymentBehavior,
            prorationBehavior = ProrationBehavior,
            items = Items
        }) : JsonSerializer.Serialize(new
        {
            version = 2,
            accountId,
            operationId,
            customerReference,
            subscriptionReference,
            paymentBehavior = PaymentBehavior,
            prorationBehavior = ProrationBehavior,
            operationMetadata = new { key = OperationMarkerKey, value = OperationMarker },
            items = Items
        });
    }

    /// <summary>Gets the paying account identifier.</summary>
    internal Guid AccountId { get; }
    /// <summary>Gets the stable operation identifier.</summary>
    internal Guid OperationId { get; }
    /// <summary>Gets the journaled provider customer.</summary>
    internal string CustomerReference { get; }
    /// <summary>Gets the recorded provider subscription.</summary>
    internal string SubscriptionReference { get; }
    /// <summary>Gets the canonical provider request version.</summary>
    internal int Version { get; }
    /// <summary>Gets the non-secret provider correlation marker, or null for a version-one replay.</summary>
    internal string? OperationMarker { get; }
    /// <summary>Gets an immutable snapshot of the ordered provider modifications.</summary>
    internal IReadOnlyList<SubscriptionChangeItem> Items { get; }
    /// <summary>Gets the exact versioned provider parameters to include in a future durable journal request.</summary>
    internal string CanonicalData { get; }

    /// <summary>Reconstructs an exact supported provider request from previously persisted canonical data.</summary>
    /// <param name="data">The persisted provider parameters.</param>
    /// <returns>The immutable request, without authorizing or submitting it.</returns>
    /// <exception cref="InvalidDataException">The persisted data is malformed, unsupported, or noncanonical.</exception>
    internal static StripeSubscriptionChangeSubmission Restore(string data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > SubscriptionChangeJournalLimits.MaximumRequestLength)
            throw new InvalidDataException("The persisted subscription change request is invalid.");
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number is not (1 or 2) ||
                !root.TryGetProperty("accountId", out var account) || account.ValueKind != JsonValueKind.String || !account.TryGetGuid(out var accountId) ||
                !root.TryGetProperty("operationId", out var operation) || operation.ValueKind != JsonValueKind.String || !operation.TryGetGuid(out var operationId) ||
                !root.TryGetProperty("items", out var itemArray) || itemArray.ValueKind != JsonValueKind.Array || itemArray.GetArrayLength() is 0 or > 20)
                throw new InvalidDataException("The persisted subscription change request is invalid.");
            var items = new List<SubscriptionChangeItem>();
            foreach (var item in itemArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("ItemReference", out var itemReference) ||
                    !item.TryGetProperty("PriceReference", out var priceReference) || !item.TryGetProperty("Quantity", out var quantity) ||
                    !item.TryGetProperty("Deleted", out var deleted) || deleted.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("The persisted subscription change request is invalid.");
                var existing = NullableString(itemReference);
                var price = NullableString(priceReference);
                long? seats = quantity.ValueKind == JsonValueKind.Null ? null :
                    quantity.ValueKind == JsonValueKind.Number && quantity.TryGetInt64(out var value) ? value :
                    throw new InvalidDataException("The persisted subscription change request is invalid.");
                items.Add(new SubscriptionChangeItem(existing, price, seats, deleted.GetBoolean()));
            }
            var customer = RequiredString(root, "customerReference");
            var subscription = RequiredString(root, "subscriptionReference");
            var result = new StripeSubscriptionChangeSubmission(accountId, operationId, customer, subscription, items, number);
            if (!string.Equals(data, result.CanonicalData, StringComparison.Ordinal))
                throw new InvalidDataException("The persisted subscription change request is not canonical.");
            return result;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The persisted subscription change request is invalid.");
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException("The persisted subscription change request is invalid.");
        }
    }

    private static string RequiredString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String && property.GetString() is { } value
            ? value : throw new InvalidDataException("The persisted subscription change request is invalid.");

    private static string? NullableString(JsonElement property) => property.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => property.GetString(),
        _ => throw new InvalidDataException("The persisted subscription change request is invalid.")
    };
}

/// <summary>Submits a test-mode Stripe subscription change for a future journaled workflow.</summary>
/// <remarks>The caller must authorize, fence and journal the exact canonical provider parameters and allocation context before submission, and reconcile every outcome.
/// A successful response does not establish that the change applied or was paid. This adapter is not registered or exposed by the API.</remarks>
internal sealed class StripeSubscriptionChangeSubmitter
{
    private readonly IStripeClient client;

    /// <summary>Creates a submitter restricted to a test-mode API key.</summary>
    /// <param name="client">The configured Stripe client.</param>
    internal StripeSubscriptionChangeSubmitter(IStripeClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var key = client.ApiKey;
        if (string.IsNullOrWhiteSpace(key) || key.Length <= 8 || key.Any(char.IsWhiteSpace) ||
            !(key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal)))
            throw new InvalidOperationException("Subscription change submissions require a Stripe test-mode key.");
        this.client = client;
    }

    /// <summary>Submits the exact journal-bound item changes with a stable provider idempotency key.</summary>
    /// <param name="request">The canonical submission parameters.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>A limited response observation, which does not prove application or payment.</returns>
    internal async Task<SubscriptionChangeAcknowledgement> SubmitAsync(StripeSubscriptionChangeSubmission request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var options = new SubscriptionUpdateOptions
        {
            PaymentBehavior = StripeSubscriptionChangeSubmission.PaymentBehavior,
            ProrationBehavior = StripeSubscriptionChangeSubmission.ProrationBehavior,
            Items = request.Items.Select(item => new SubscriptionItemOptions
            {
                Id = item.ItemReference,
                Price = item.PriceReference,
                Quantity = item.Quantity,
                Deleted = item.Deleted ? true : null
            }).ToList()
        };
        if (request.OperationMarker is not null)
            options.Metadata = new Dictionary<string, string> { [StripeSubscriptionChangeSubmission.OperationMarkerKey] = request.OperationMarker };
        var subscription = await new SubscriptionService(client).UpdateAsync(request.SubscriptionReference, options,
            Request("subscription-change", request.AccountId, request.OperationId), timeout.Token);
        if (!string.Equals(subscription.Id, request.SubscriptionReference, StringComparison.Ordinal) ||
            !string.Equals(subscription.CustomerId, request.CustomerReference, StringComparison.Ordinal) ||
            StripeResponseFields.RequiredBoolean(subscription, "livemode"))
            throw new InvalidOperationException("Stripe returned an invalid subscription change response.");
        var (pending, expiresAt) = StripePendingSubscriptionUpdate.Read(subscription);
        var raw = subscription.RawJsonElement!.Value;
        var reported = raw.TryGetProperty("latest_invoice", out var invoice);
        string? reference = null;
        if (reported && invoice.ValueKind != JsonValueKind.Null)
        {
            if (invoice.ValueKind == JsonValueKind.Object && invoice.TryGetProperty("id", out var id))
                invoice = id;
            if (invoice.ValueKind != JsonValueKind.String || invoice.GetString() is not { } value || !InvoiceQueryService.IsValidCursor(value))
                throw new InvalidOperationException("Stripe returned an invalid latest invoice reference.");
            reference = value;
        }
        return new SubscriptionChangeAcknowledgement(pending, expiresAt, reported, reference, ReadPendingMarker(raw, pending, request.OperationMarker));
    }

    private static bool? ReadPendingMarker(JsonElement raw, bool? pending, string? expected)
    {
        if (pending != true || expected is null)
            return null;
        var update = raw.GetProperty("pending_update");
        if (!update.TryGetProperty("metadata", out var metadata) || metadata.ValueKind == JsonValueKind.Null)
            return null;
        if (metadata.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Stripe returned invalid pending-update metadata.");
        var markers = metadata.EnumerateObject().Where(item => item.NameEquals(StripeSubscriptionChangeSubmission.OperationMarkerKey)).Take(2).ToArray();
        if (markers.Length == 0)
            return false;
        if (markers.Length != 1 || markers[0].Value.ValueKind != JsonValueKind.String || markers[0].Value.GetString() is not { } marker || marker.Length > 500)
            throw new InvalidOperationException("Stripe returned an invalid pending-update operation marker.");
        return string.Equals(marker, expected, StringComparison.Ordinal);
    }
}
