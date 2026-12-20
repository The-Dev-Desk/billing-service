namespace Billing.Application.Payments;

/// <summary>Compares a journaled change's price totals with a bounded current provider read.</summary>
/// <remarks>This informational comparison does not establish payment, application, or entitlement.</remarks>
public sealed class SubscriptionChangeQuantityComparisonService
{
    private readonly SubscriptionChangeStatusService statuses;
    private readonly ISubscriptionReader subscriptions;
    private readonly TimeProvider clock;

    /// <summary>Creates a subscription change quantity comparison service.</summary>
    /// <param name="statuses">The authorized journaled change reader.</param>
    /// <param name="subscriptions">The current provider subscription reader.</param>
    /// <param name="clock">The comparison clock.</param>
    public SubscriptionChangeQuantityComparisonService(SubscriptionChangeStatusService statuses, ISubscriptionReader subscriptions, TimeProvider clock)
    {
        this.statuses = statuses ?? throw new ArgumentNullException(nameof(statuses));
        this.subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Compares the saved baseline and proposed totals after checking current payer and organization authority.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded test-mode Checkout session.</param>
    /// <param name="operationId">The stable change operation identifier.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The informational comparison, or null when the operation or association is not recorded.</returns>
    public async Task<SubscriptionChangeQuantityComparison?> CompareAsync(Guid accountId, string sessionReference, Guid operationId, string accessToken,
        CancellationToken cancellationToken)
    {
        var change = await statuses.FindAuthorizedAsync(accountId, sessionReference, operationId, accessToken, cancellationToken);
        if (change is null)
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var page = await subscriptions.ListItemsAsync(change.CustomerReference, change.SubscriptionReference, null, timeout.Token);
        if ((page.HasPendingUpdate == true) != page.PendingUpdateExpiresAt.HasValue)
            throw new InvalidDataException("The subscription has an invalid pending-update observation.");
        var (baseline, baselineReason) = CheckoutQuantityComparisonService.Compare(change.BaselineLines, page);
        var (proposed, proposedReason) = CheckoutQuantityComparisonService.Compare(change.DesiredLines, page);
        if (!string.Equals(baselineReason, proposedReason, StringComparison.Ordinal))
            throw new InvalidDataException("The subscription comparison returned inconsistent completeness.");
        return new SubscriptionChangeQuantityComparison(operationId, change.SubscriptionReference, baseline, proposed, baselineReason,
            page.HasPendingUpdate, page.PendingUpdateExpiresAt, clock.GetUtcNow());
    }
}
