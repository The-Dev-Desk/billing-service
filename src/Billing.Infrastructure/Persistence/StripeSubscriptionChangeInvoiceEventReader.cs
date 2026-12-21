using System.Text.Json;
using Billing.Application.Payments;
using Billing.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Reads bounded invoice-created correlations from the verified Stripe inbox.</summary>
/// <remarks>Correlations are not proof of payment, application, or entitlement.</remarks>
public sealed class StripeSubscriptionChangeInvoiceEventReader : ISubscriptionChangeInvoiceEventReader
{
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates a reader for the Billing webhook inbox.</summary>
    /// <param name="contexts">The Billing database context factory.</param>
    public StripeSubscriptionChangeInvoiceEventReader(IDbContextFactory<BillingDbContext> contexts) =>
        this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> FindAsync(Guid accountId, Guid operationId, string customerReference, string subscriptionReference,
        CancellationToken cancellationToken)
    {
        StripeOperationHelpers.ValidateIdentifiers(accountId, operationId);
        if (string.IsNullOrWhiteSpace(customerReference) || customerReference != customerReference.Trim() ||
            subscriptionReference is null || !SubscriptionQueryService.IsValidCursor(subscriptionReference))
            throw new ArgumentException("Valid customer and subscription references are required.");
        var key = StripeOperationHelpers.Request("subscription-change", accountId, operationId).IdempotencyKey;
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var events = await context.Set<StripeWebhookRecord>().AsNoTracking()
            .Where(item => item.EventType == "invoice.created" && item.RequestIdempotencyKey == key)
            .OrderBy(item => item.Reference).Take(2).ToListAsync(cancellationToken);
        var invoices = new List<string>(events.Count);
        foreach (var record in events)
        {
            var reference = WebhookReconciliation.ReadObjectReference(record, "invoice", "invoice.",
                reference => reference is not null && InvoiceQueryService.IsValidCursor(reference));
            using var document = JsonDocument.Parse(record.Payload);
            var root = document.RootElement;
            var invoice = root.GetProperty("data").GetProperty("object");
            if (!invoice.TryGetProperty("customer", out var customer) || customer.ValueKind != JsonValueKind.String ||
                !string.Equals(customer.GetString(), customerReference, StringComparison.Ordinal) ||
                !invoice.TryGetProperty("livemode", out var liveMode) || liveMode.ValueKind != JsonValueKind.False ||
                !string.Equals(StripeInvoiceReader.ReadSubscriptionReference(invoice), subscriptionReference, StringComparison.Ordinal) ||
                !root.TryGetProperty("request", out var eventRequest) || eventRequest.ValueKind != JsonValueKind.Object ||
                !eventRequest.TryGetProperty("idempotency_key", out var eventKey) || eventKey.ValueKind != JsonValueKind.String ||
                !string.Equals(eventKey.GetString(), key, StringComparison.Ordinal) || record.EventType != "invoice.created")
                throw new InvalidDataException("A stored invoice-created event conflicts with the journaled subscription change.");
            invoices.Add(reference);
        }
        return invoices;
    }
}
