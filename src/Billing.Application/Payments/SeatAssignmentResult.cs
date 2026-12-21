namespace Billing.Application.Payments;

/// <summary>Describes the result of attempting to assign a proposed seat.</summary>
public enum SeatAssignmentResult
{
    /// <summary>A new user assignment was recorded.</summary>
    Assigned,
    /// <summary>The same user was already assigned.</summary>
    AlreadyAssigned,
    /// <summary>The original proposal has no unassigned seats for the organization and module.</summary>
    CapacityReached,
    /// <summary>The recorded proposal or organization association is no longer available.</summary>
    Unavailable
}
