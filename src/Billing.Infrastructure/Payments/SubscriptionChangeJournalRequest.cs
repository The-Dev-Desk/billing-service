using System.Text.Json;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;

namespace Billing.Infrastructure.Payments;

/// <summary>Captures a proposed organization allocation, its prior provider items, and the exact provider request.</summary>
/// <remarks>This is sensitive operational data, not evidence that a change was authorized, submitted, applied, or paid.</remarks>
internal sealed class SubscriptionChangeJournalRequest
{
    private readonly IReadOnlyList<BaselineItem> baseline;
    private readonly IReadOnlyList<AllocationItem> allocations;

    private SubscriptionChangeJournalRequest(string sessionReference, StripeSubscriptionChangeSubmission provider,
        IEnumerable<BaselineItem> baseline, IEnumerable<AllocationItem> allocations)
    {
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            throw new ArgumentException("A valid test-mode Checkout session is required.", nameof(sessionReference));
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(allocations);
        var oldItems = baseline.Take(21).ToArray();
        var proposed = allocations.Take(21).ToArray();
        if (oldItems.Length is 0 or > 20 || oldItems.Any(item => item is null || item.ItemReference is null ||
            !SubscriptionQueryService.IsValidItemCursor(item.ItemReference) || item.PriceReference is null ||
            !ProviderCursor.IsValid(item.PriceReference, "price_") || item.Quantity <= 0) ||
            oldItems.Select(item => item.ItemReference).Distinct(StringComparer.Ordinal).Count() != oldItems.Length ||
            oldItems.Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).Count() != oldItems.Length ||
            proposed.Length is 0 or > 20 || proposed.Any(item => item is null || item.PriceReference is null ||
            !ProviderCursor.IsValid(item.PriceReference, "price_")))
            throw new ArgumentException("The subscription change basis or allocation is invalid.");
        var draft = new CheckoutDraft(provider.AccountId, proposed.Select(item => new ModulePurchase(item.OrganizationId, item.ModuleCode, item.Seats)));
        if (proposed.GroupBy(item => item.ModuleCode, StringComparer.Ordinal).Any(group =>
            group.Select(item => item.PriceReference).Distinct(StringComparer.Ordinal).Count() != 1))
            throw new ArgumentException("A module must resolve to one provider price.", nameof(allocations));

        var desired = proposed.GroupBy(item => item.PriceReference, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Seats), StringComparer.Ordinal);
        var current = oldItems.Select(item => new SubscriptionItemView(item.ItemReference, item.PriceReference, item.Quantity, null, null)).ToArray();
        if (!SubscriptionChangeItemPlanner.Plan(current, desired).SequenceEqual(provider.Items))
            throw new ArgumentException("The provider modifications do not match the recorded basis and allocation.", nameof(provider));

        SessionReference = sessionReference;
        Provider = provider;
        this.baseline = Array.AsReadOnly(oldItems.OrderBy(item => item.ItemReference, StringComparer.Ordinal).ToArray());
        this.allocations = Array.AsReadOnly(proposed.OrderBy(item => item.OrganizationId).ThenBy(item => item.ModuleCode, StringComparer.Ordinal).ToArray());
        Purchases = Array.AsReadOnly(draft.Items.OrderBy(item => item.OrganizationId).ThenBy(item => item.ModuleCode, StringComparer.Ordinal).ToArray());
        BaselineLines = Array.AsReadOnly(oldItems.OrderBy(item => item.PriceReference, StringComparer.Ordinal)
            .Select(item => new CheckoutLine(item.PriceReference, item.Quantity)).ToArray());
        DesiredLines = Array.AsReadOnly(desired.OrderBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => new CheckoutLine(item.Key, item.Value)).ToArray());
        using var providerDocument = JsonDocument.Parse(provider.CanonicalData);
        CanonicalData = JsonSerializer.Serialize(new
        {
            version = 1,
            sessionReference,
            provider = providerDocument.RootElement,
            baseline = this.baseline,
            allocations = this.allocations
        });
        if (CanonicalData.Length > SubscriptionChangeJournalLimits.MaximumRequestLength)
            throw new ArgumentException("The subscription change request exceeds the journal limit.");
    }

    /// <summary>Gets the Checkout session used to associate the subscription with its payer.</summary>
    internal string SessionReference { get; }
    /// <summary>Gets the exact provider request.</summary>
    internal StripeSubscriptionChangeSubmission Provider { get; }
    /// <summary>Gets the immutable proposed organization purchases for future authorization checks.</summary>
    internal IReadOnlyList<ModulePurchase> Purchases { get; }
    /// <summary>Gets the saved pre-change provider price totals.</summary>
    internal IReadOnlyList<CheckoutLine> BaselineLines { get; }
    /// <summary>Gets the saved proposed provider price totals.</summary>
    internal IReadOnlyList<CheckoutLine> DesiredLines { get; }
    /// <summary>Gets the complete deterministic journal data.</summary>
    internal string CanonicalData { get; }

    /// <summary>Builds a journal request from an authorized, point-in-time provider plan.</summary>
    /// <param name="plan">The authorized allocation and checked provider items.</param>
    /// <param name="operationId">The stable operation identifier.</param>
    /// <returns>The canonical request, which still requires fencing and reconciliation.</returns>
    internal static SubscriptionChangeJournalRequest Create(PreparedSubscriptionChange plan, Guid operationId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var authorized = plan.Authorized;
        var provider = new StripeSubscriptionChangeSubmission(authorized.AccountId, operationId, authorized.CustomerReference,
            authorized.Basis.Completion.SubscriptionReference, plan.Changes);
        ValidatePage(plan.Page);
        return new SubscriptionChangeJournalRequest(authorized.SessionReference, provider,
            plan.Page.Items.Select(item => new BaselineItem(item.Reference, item.PriceReference, item.Quantity!.Value)),
            authorized.Allocations.Select(item => new AllocationItem(item.Purchase.OrganizationId, item.Purchase.ModuleCode,
                item.Purchase.Seats, item.PriceReference)));
    }

    /// <summary>Builds a journal request from a validated provider basis and the current server catalog.</summary>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="provider">The exact provider request.</param>
    /// <param name="items">The complete current provider item page.</param>
    /// <param name="purchases">The complete desired organization purchases.</param>
    /// <param name="catalog">The server-owned catalog used to resolve prices.</param>
    /// <returns>The immutable journal request; callers must separately check current authorization and provider state.</returns>
    internal static SubscriptionChangeJournalRequest Create(string sessionReference, StripeSubscriptionChangeSubmission provider,
        SubscriptionItemPage items, IEnumerable<ModulePurchase> purchases, CheckoutCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(purchases);
        ArgumentNullException.ThrowIfNull(catalog);
        ValidatePage(items);
        var draft = new CheckoutDraft(provider.AccountId, purchases);
        return new SubscriptionChangeJournalRequest(sessionReference, provider,
            items.Items.Select(item => new BaselineItem(item.Reference, item.PriceReference, item.Quantity!.Value)),
            draft.Items.Select(item => new AllocationItem(item.OrganizationId, item.ModuleCode, item.Seats, catalog.ResolvePrice(item.ModuleCode))));
    }

    private static void ValidatePage(SubscriptionItemPage page)
    {
        if (page.NextCursor is not null || page.HasPendingUpdate != false || page.PendingUpdateExpiresAt is not null || page.Items is null ||
            page.Items.Count is 0 or > 20 || page.Items.Any(item => item is null || item.Quantity is null))
            throw new ArgumentException("A complete subscription page with no pending update and known quantities is required.", nameof(page));
    }

    /// <summary>Restores an exact, supported journal request and checks its journal-row association.</summary>
    /// <param name="entry">The payer-scoped journal entry.</param>
    /// <returns>The validated request, without authorizing or submitting it.</returns>
    /// <exception cref="InvalidDataException">The journal data is malformed, unsupported, or noncanonical.</exception>
    internal static SubscriptionChangeJournalRequest Restore(SubscriptionChangeJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var result = RestoreData(entry.RequestData);
        if (result.Provider.AccountId != entry.BillingAccountId || result.Provider.OperationId != entry.OperationId ||
            !string.Equals(result.Provider.SubscriptionReference, entry.SubscriptionReference, StringComparison.Ordinal))
            throw new InvalidDataException("The subscription change request has a conflicting journal association.");
        return result;
    }

    private static SubscriptionChangeJournalRequest RestoreData(string data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > SubscriptionChangeJournalLimits.MaximumRequestLength)
            throw new InvalidDataException("The subscription change journal request is invalid.");
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value) || value != 1 ||
                !root.TryGetProperty("sessionReference", out var session) || session.ValueKind != JsonValueKind.String ||
                session.GetString() is not { } sessionReference || !root.TryGetProperty("provider", out var providerData) ||
                providerData.ValueKind != JsonValueKind.Object || !root.TryGetProperty("baseline", out var baselineData) ||
                baselineData.ValueKind != JsonValueKind.Array || baselineData.GetArrayLength() is 0 or > 20 ||
                !root.TryGetProperty("allocations", out var allocationsData) || allocationsData.ValueKind != JsonValueKind.Array ||
                allocationsData.GetArrayLength() is 0 or > 20)
                throw new InvalidDataException("The subscription change journal request is invalid.");
            var provider = StripeSubscriptionChangeSubmission.Restore(providerData.GetRawText());
            var baseline = baselineData.Deserialize<BaselineItem[]>() ?? throw new InvalidDataException("The subscription change journal request is invalid.");
            var allocations = allocationsData.Deserialize<AllocationItem[]>() ?? throw new InvalidDataException("The subscription change journal request is invalid.");
            var result = new SubscriptionChangeJournalRequest(sessionReference, provider, baseline, allocations);
            if (!string.Equals(data, result.CanonicalData, StringComparison.Ordinal))
                throw new InvalidDataException("The subscription change journal request is not canonical.");
            return result;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The subscription change journal request is invalid.");
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException("The subscription change journal request is invalid.");
        }
    }

    private sealed record BaselineItem(string ItemReference, string PriceReference, long Quantity);
    private sealed record AllocationItem(Guid OrganizationId, string ModuleCode, int Seats, string PriceReference);
}
