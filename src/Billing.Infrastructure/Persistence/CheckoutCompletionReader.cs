using Billing.Application.Payments;
using Microsoft.EntityFrameworkCore;

namespace Billing.Infrastructure.Persistence;

/// <summary>Reads payer-scoped Checkout completion associations from the Billing database.</summary>
public sealed class CheckoutCompletionReader : ICheckoutCompletionReader, ICheckoutComparisonReader
{
    private readonly IDbContextFactory<BillingDbContext> contexts;

    /// <summary>Creates a completion reader using the Billing database context factory.</summary>
    /// <param name="contexts">The database context factory.</param>
    public CheckoutCompletionReader(IDbContextFactory<BillingDbContext> contexts) => this.contexts = contexts ?? throw new ArgumentNullException(nameof(contexts));

    /// <inheritdoc />
    public async Task<CheckoutCompletion?> FindAsync(Guid accountId, string customerReference, string sessionReference, CancellationToken cancellationToken)
        => (await FindBasisAsync(accountId, customerReference, sessionReference, cancellationToken))?.Completion;

    async Task<CheckoutComparisonBasis?> ICheckoutComparisonReader.FindAsync(Guid accountId, string customerReference,
        string sessionReference, CancellationToken cancellationToken) => await FindBasisAsync(accountId, customerReference, sessionReference, cancellationToken);

    private async Task<CheckoutComparisonBasis?> FindBasisAsync(Guid accountId, string customerReference, string sessionReference, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A billing account identifier is required.", nameof(accountId));
        if (string.IsNullOrWhiteSpace(customerReference))
            throw new ArgumentException("A customer reference is required.", nameof(customerReference));
        if (sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_"))
            throw new ArgumentException("A valid Checkout session reference is required.", nameof(sessionReference));
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        var record = await context.Set<CheckoutCompletionRecord>().AsNoTracking().SingleOrDefaultAsync(item => item.BillingAccountId == accountId &&
            item.CustomerReference == customerReference && item.SessionReference == sessionReference, cancellationToken);
        if (record is null)
            return null;
        if (!SubscriptionQueryService.IsValidCursor(record.SubscriptionReference) || string.IsNullOrEmpty(record.SubscriptionReference))
            throw new InvalidDataException("The recorded Checkout subscription reference is invalid.");
        if (record.PaymentStatus is not (null or "paid" or "unpaid" or "no_payment_required"))
            throw new InvalidDataException("The recorded Checkout payment status is invalid.");
        var (proposal, lines) = CheckoutProposalReader.ParseWithLines(accountId, record.OperationId, record.RequestData, true);
        return new CheckoutComparisonBasis(new CheckoutCompletion(record.SessionReference, record.SubscriptionReference, proposal, record.RefreshedAt,
            record.PaymentStatus), lines);
    }
}
