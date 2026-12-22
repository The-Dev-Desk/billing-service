using System.Text.Json;
using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Reads and validates proposed allocations from the current Checkout journal entry.</summary>
public sealed class CheckoutProposalReader : ICheckoutProposalReader
{
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates a proposal reader using the Billing database context factory.</summary>
    /// <param name="contexts">The database context factory.</param>
    public CheckoutProposalReader(IDbContextFactory<BillingDbContext> contexts) => this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));

    /// <inheritdoc />
    public async Task<CheckoutProposal?> FindAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var operation = await context.Set<ExternalOperationRecord>().AsNoTracking()
            .Where(item => item.BillingAccountId == accountId && item.Kind == (int)ExternalOperationKind.Checkout)
            .Select(item => new { item.OperationId, item.RequestData, item.ResultReference })
            .SingleOrDefaultAsync(cancellationToken);
        if (operation is null)
            return null;
        return Parse(accountId, operation.OperationId, operation.RequestData, operation.ResultReference is not null);
    }

    /// <summary>Parses a canonical Checkout request without treating it as evidence of payment.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The journaled operation identifier.</param>
    /// <param name="requestData">The canonical Checkout request.</param>
    /// <param name="sessionRecorded">Whether a session reference was recorded.</param>
    /// <returns>The validated proposal.</returns>
    internal static CheckoutProposal Parse(Guid accountId, Guid operationId, string requestData, bool sessionRecorded)
        => ParseWithLines(accountId, operationId, requestData, sessionRecorded).Proposal;

    /// <summary>Parses the proposal and its original provider-price totals.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The journaled operation identifier.</param>
    /// <param name="requestData">The canonical Checkout request.</param>
    /// <param name="sessionRecorded">Whether a session reference was recorded.</param>
    /// <returns>The proposal and aggregated original price quantities.</returns>
    internal static (CheckoutProposal Proposal, IReadOnlyList<CheckoutLine> Lines) ParseWithLines(
        Guid accountId, Guid operationId, string requestData, bool sessionRecorded)
    {
        try
        {
            using var document = JsonDocument.Parse(requestData);
            var root = document.RootElement;
            var version = Required(root, "version");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var value) || value is not (2 or 3))
                throw new InvalidDataException("The Checkout request version does not contain a supported allocation.");
            string? previousReference = null;
            if (value == 3)
            {
                var previous = Required(root, "previousSession");
                if (previous.ValueKind != JsonValueKind.String || previous.GetString() is not { } reference ||
                    !ProviderCursor.IsValid(reference, "cs_test_"))
                    throw new InvalidDataException("The Checkout replacement reference is invalid.");
                previousReference = reference;
            }
            var items = Required(root, "items");
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > CheckoutDraft.MaximumItems)
                throw new InvalidDataException("The Checkout allocation is invalid.");
            var purchases = new List<ModulePurchase>();
            var lines = new List<CheckoutLine>();
            foreach (var item in items.EnumerateArray())
            {
                var organization = Required(item, "OrganizationId");
                var module = Required(item, "ModuleCode");
                var seats = Required(item, "Seats");
                var price = Required(item, "PriceReference");
                if (organization.ValueKind != JsonValueKind.String || !Guid.TryParseExact(organization.GetString(), "D", out var organizationId) ||
                    module.ValueKind != JsonValueKind.String || module.GetString() is not { } moduleCode ||
                    seats.ValueKind != JsonValueKind.Number || !seats.TryGetInt32(out var seatCount) ||
                    price.ValueKind != JsonValueKind.String || price.GetString() is not { } priceReference || !ProviderCursor.IsValid(priceReference, "price_"))
                    throw new InvalidDataException("The Checkout allocation item is invalid.");
                purchases.Add(new ModulePurchase(organizationId, moduleCode, seatCount));
                lines.Add(new CheckoutLine(priceReference, seatCount));
            }
            var draft = new CheckoutDraft(accountId, purchases);
            if (operationId == Guid.Empty)
                throw new InvalidDataException("The Checkout operation identifier is invalid.");
            var totals = lines.GroupBy(item => item.PriceReference, StringComparer.Ordinal)
                .Select(group => new CheckoutLine(group.Key, group.Sum(item => item.Quantity))).ToArray();
            return (new CheckoutProposal(operationId, sessionRecorded, draft.Items) { PreviousSessionReference = previousReference }, totals);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The Checkout request is not valid JSON.", exception);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("The Checkout allocation is invalid.", exception);
        }
    }

    private static JsonElement Required(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The Checkout request has an invalid object.");
        JsonElement result = default;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.Ordinal))
                continue;
            if (found)
                throw new InvalidDataException("The Checkout request contains duplicate properties.");
            result = property.Value;
            found = true;
        }
        return found ? result : throw new InvalidDataException("The Checkout request is missing a required property.");
    }
}
