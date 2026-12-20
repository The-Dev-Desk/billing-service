namespace Billing.Domain.Subscriptions;

/// <summary>Describes a proposed seat purchase for one organization's module.</summary>
public sealed class ModulePurchase
{
    /// <summary>Creates a proposed module purchase.</summary>
    /// <param name="organizationId">The organization that would receive the seats.</param>
    /// <param name="moduleCode">The application-owned module identifier.</param>
    /// <param name="seats">The number of seats to purchase.</param>
    /// <exception cref="ArgumentException">The organization or module identifier is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The seat count is not positive.</exception>
    public ModulePurchase(Guid organizationId, string moduleCode, int seats)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("An organization identifier is required.", nameof(organizationId));
        if (string.IsNullOrWhiteSpace(moduleCode) || moduleCode != moduleCode.Trim() || moduleCode.Length > 100)
            throw new ArgumentException("A module code of at most 100 characters is required without surrounding whitespace.", nameof(moduleCode));
        if (seats <= 0)
            throw new ArgumentOutOfRangeException(nameof(seats), "At least one seat is required.");

        OrganizationId = organizationId;
        ModuleCode = moduleCode;
        Seats = seats;
    }

    /// <summary>Gets the organization that would receive the seats.</summary>
    public Guid OrganizationId { get; }

    /// <summary>Gets the application-owned module identifier.</summary>
    public string ModuleCode { get; }

    /// <summary>Gets the proposed number of seats.</summary>
    public int Seats { get; }
}
