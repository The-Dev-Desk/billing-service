namespace Billing.Infrastructure.Persistence;

/// <summary>Stores an Identity user assignment to an original Checkout proposal.</summary>
internal sealed class SeatAssignmentRecord
{
    /// <summary>Gets or sets the paying account identifier.</summary>
    public Guid BillingAccountId { get; set; }

    /// <summary>Gets or sets the recorded Checkout session reference.</summary>
    public string SessionReference { get; set; } = string.Empty;

    /// <summary>Gets or sets the linked organization identifier.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Gets or sets the application module code.</summary>
    public string ModuleCode { get; set; } = string.Empty;

    /// <summary>Gets or sets the Identity user identifier.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the Identity membership observed during assignment.</summary>
    public Guid MembershipId { get; set; }

    /// <summary>Gets or sets the database-generated assignment version.</summary>
    public byte[] Version { get; set; } = [];

    /// <summary>Gets or sets when the assignment was recorded.</summary>
    public DateTimeOffset AssignedAt { get; set; }
}
