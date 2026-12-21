using Billing.Application.Authorization;
using Billing.Application.Features.BillingAccounts;

namespace Billing.Application.Payments;

/// <summary>Manages user assignments to seats in an original Checkout proposal.</summary>
/// <remarks>Assignments do not grant access or prove payment, current capacity, or continuing membership.</remarks>
public sealed class SeatAssignmentService
{
    private readonly BillingCustomerAccess customers;
    private readonly ICheckoutCompletionReader completions;
    private readonly CheckoutProposalService proposals;
    private readonly IOrganizationMemberVerifier members;
    private readonly ISeatAssignmentStore assignments;

    /// <summary>Creates an assignment coordinator.</summary>
    /// <param name="customers">The authorized customer resolver.</param>
    /// <param name="completions">The recorded Checkout association reader.</param>
    /// <param name="proposals">The current proposal-authority verifier.</param>
    /// <param name="members">The current Identity membership verifier.</param>
    /// <param name="assignments">The assignment store.</param>
    public SeatAssignmentService(BillingCustomerAccess customers, ICheckoutCompletionReader completions, CheckoutProposalService proposals,
        IOrganizationMemberVerifier members, ISeatAssignmentStore assignments)
    {
        this.customers = customers ?? throw new ArgumentNullException(nameof(customers));
        this.completions = completions ?? throw new ArgumentNullException(nameof(completions));
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.members = members ?? throw new ArgumentNullException(nameof(members));
        this.assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
    }

    /// <summary>Assigns an active member within the proposal's original seat limit.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The assignment outcome, or null when the proposal is unavailable.</returns>
    public async Task<SeatAssignmentResult?> AssignAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode,
        Guid userId, string accessToken, CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, userId);
        if (!await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken))
            return null;
        var membershipId = await members.FindActiveMembershipIdAsync(organizationId, userId, accessToken, cancellationToken);
        if (membershipId is null || membershipId == Guid.Empty)
            throw new BillingAccountAccessException();
        if (!await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken))
            return null;
        var currentMembershipId = await members.FindActiveMembershipIdAsync(organizationId, userId, accessToken, cancellationToken);
        if (currentMembershipId != membershipId)
            throw new BillingAccountAccessException();
        return await assignments.AssignAsync(accountId, sessionReference, organizationId, moduleCode, userId, membershipId.Value, cancellationToken);
    }

    /// <summary>Removes an assignment without requiring the target user to remain active.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the authorized proposal remains available.</returns>
    public async Task<bool> RemoveAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid userId,
        string accessToken, CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, userId);
        return await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken) &&
            await assignments.RemoveAsync(accountId, sessionReference, organizationId, moduleCode, userId, cancellationToken);
    }

    /// <summary>Lists assignments after verifying current payer and organization authority.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="after">The prior user cursor, or null.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The page, or null when the proposal is unavailable.</returns>
    public async Task<SeatAssignmentPage?> ListAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? after,
        string accessToken, CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, after);
        if (!await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken))
            return null;
        return await assignments.ListAsync(accountId, sessionReference, organizationId, moduleCode, after, cancellationToken);
    }

    /// <summary>Removes unchanged assignments whose original Identity membership no longer exists.</summary>
    /// <remarks>This explicit bounded operation does not synchronize disabled users, grant access, or reserve Identity state.</remarks>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="after">The prior user cursor, or null.</param>
    /// <param name="accessToken">The independently validated caller token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The bounded cleanup result, or null when the authorized proposal is unavailable.</returns>
    public async Task<SeatMembershipReconciliation?> ReconcileMembershipsAsync(Guid accountId, string sessionReference, Guid organizationId,
        string moduleCode, Guid? after, string accessToken, CancellationToken cancellationToken)
    {
        Validate(accountId, sessionReference, organizationId, moduleCode, after);
        if (!await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken))
            return null;
        var page = await assignments.ListBindingsAsync(accountId, sessionReference, organizationId, moduleCode, after, cancellationToken);
        if (page is null)
            return null;
        if (page.Bindings.Count == 0)
            return new SeatMembershipReconciliation(0, page.NextCursor);
        var users = page.Bindings.Select(item => item.UserId).ToArray();
        var current = await members.FindExistingMembershipIdsAsync(organizationId, users, accessToken, cancellationToken);
        if (current.Any(item => !users.Contains(item.Key) || item.Value == Guid.Empty))
            throw new InvalidDataException("Identity returned unexpected membership bindings.");
        var orphaned = page.Bindings.Where(item => !current.TryGetValue(item.UserId, out var membershipId) || membershipId != item.MembershipId).ToArray();
        if (orphaned.Length == 0)
            return new SeatMembershipReconciliation(0, page.NextCursor);
        if (!await HasAuthorizedProposalAsync(accountId, sessionReference, organizationId, moduleCode, accessToken, cancellationToken))
            return null;
        var removed = await assignments.RemoveBindingsAsync(accountId, sessionReference, organizationId, moduleCode, orphaned, cancellationToken);
        return removed is null ? null : new SeatMembershipReconciliation(removed.Value, page.NextCursor);
    }

    private async Task<bool> HasAuthorizedProposalAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode,
        string accessToken, CancellationToken cancellationToken)
    {
        var customer = await customers.GetAsync(accountId, accessToken, cancellationToken);
        var completion = await completions.FindAsync(accountId, customer, sessionReference, cancellationToken);
        if (completion is null)
            return false;
        await proposals.EnsureAuthorizedAsync(accountId, completion.Proposal, accessToken, cancellationToken);
        return completion.Proposal.Items.Any(item => item.OrganizationId == organizationId &&
            string.Equals(item.ModuleCode, moduleCode, StringComparison.Ordinal));
    }

    private static void Validate(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? userId)
    {
        if (accountId == Guid.Empty || organizationId == Guid.Empty || userId == Guid.Empty ||
            sessionReference is null || !ProviderCursor.IsValid(sessionReference, "cs_test_") ||
            moduleCode is null || !CheckoutCatalog.IsValidModuleCursor(moduleCode))
            throw new ArgumentException("Valid account, Checkout, organization, module, and user identifiers are required.");
    }
}
