namespace Billing.Application.Payments;

/// <summary>Persists user assignments against an original Checkout proposal.</summary>
/// <remarks>Assignments are not evidence of payment, current capacity, membership, or access.</remarks>
public interface ISeatAssignmentStore
{
    /// <summary>Atomically assigns a user without exceeding the recorded proposal's capacity.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="membershipId">The observed active Identity membership identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The assignment outcome.</returns>
    Task<SeatAssignmentResult> AssignAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid userId, Guid membershipId,
        CancellationToken cancellationToken);

    /// <summary>Removes an assignment if it exists.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="userId">The Identity user identifier.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the recorded proposal remains available.</returns>
    Task<bool> RemoveAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid userId,
        CancellationToken cancellationToken);

    /// <summary>Lists assignments for a recorded proposal in bounded pages.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="after">The prior user cursor, or null.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The assignment page, or null when the recorded proposal is unavailable.</returns>
    Task<SeatAssignmentPage?> ListAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? after,
        CancellationToken cancellationToken);

    /// <summary>Reads a bounded page of assignment membership bindings.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="after">The prior user cursor, or null.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The bindings, or null when the recorded proposal is unavailable.</returns>
    Task<SeatMembershipPage?> ListBindingsAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode, Guid? after,
        CancellationToken cancellationToken);

    /// <summary>Removes only assignments whose user and membership bindings are unchanged.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="sessionReference">The recorded Checkout session.</param>
    /// <param name="organizationId">The linked organization.</param>
    /// <param name="moduleCode">The application module code.</param>
    /// <param name="bindings">At most twenty distinct observed bindings to remove.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number removed, or null if the recorded proposal is unavailable.</returns>
    Task<int?> RemoveBindingsAsync(Guid accountId, string sessionReference, Guid organizationId, string moduleCode,
        IReadOnlyList<SeatMembershipBinding> bindings, CancellationToken cancellationToken);
}
