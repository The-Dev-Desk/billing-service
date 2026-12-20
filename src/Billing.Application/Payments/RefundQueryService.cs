using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Reads reconciled refunds after checking current payer authority.</summary>
public sealed class RefundQueryService
{
    private readonly BillingCustomerAccess customers;
    private readonly IRefundSnapshotReader refunds;

    /// <summary>Creates a refund query service.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="refunds">The refund snapshot reader.</param>
    public RefundQueryService(BillingCustomerAccess customers, IRefundSnapshotReader refunds)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.refunds = refunds ?? throw new ArgumentNullException(nameof(refunds));
    }

    /// <summary>Validates an optional refund pagination cursor.</summary>
    /// <param name="cursor">The provider refund identifier, or null for the first page.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidCursor(string? cursor) => ProviderCursor.IsValid(cursor, "re_");

    /// <summary>Reads a page of reconciled refunds for an authorized payer.</summary>
    /// <param name="accountId">The payer identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cursor">The refund cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The refund snapshot page, which may be incomplete or stale.</returns>
    /// <exception cref="ArgumentException">The cursor is malformed.</exception>
    /// <exception cref="BillingAccountAccessException">The payer is inaccessible to the caller.</exception>
    /// <exception cref="CustomerNotReadyException">Customer creation has not completed.</exception>
    public async Task<RefundPage> ListAsync(Guid accountId, string accessToken, string? cursor, CancellationToken cancellationToken)
    {
        if (!IsValidCursor(cursor))
            throw new ArgumentException("The refund cursor is invalid.", nameof(cursor));
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        return await refunds.ListAsync(accountId, customer, cursor, cancellationToken);
    }
}
