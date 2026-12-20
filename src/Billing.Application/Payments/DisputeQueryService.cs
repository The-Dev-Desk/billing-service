using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads reconciled disputes after checking current payer authority.</summary>
public sealed class DisputeQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly IDisputeSnapshotReader disputes;

    /// <summary>Creates a dispute query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="disputes">The dispute snapshot reader.</param>
    public DisputeQueryService(BillingCustomerAccess customers, IDisputeSnapshotReader disputes)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.disputes = disputes ?? throw new ArgumentNullException(nameof(disputes));
    }

    /// <summary>Validates an optional dispute pagination cursor.</summary>
    /// <param name="cursor">The provider dispute identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "du_");

    /// <summary>Reads a page of reconciled disputes for an authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cursor">The dispute cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The dispute snapshot page, which may be incomplete or stale.</returns>
    /// <exception cref="ArgumentException">The cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<DisputePage> ListAsync(Guid accountId, string accessToken, string? cursor, CancellationToken cancellationToken)
    {
        if (!IsValidCursor(cursor))
            throw new ArgumentException("The dispute cursor is invalid.", nameof(cursor));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await disputes.ListAsync(accountId, customer, cursor, cancellationToken);
    }
}
