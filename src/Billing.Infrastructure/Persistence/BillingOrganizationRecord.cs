namespace Billing.Infrastructure.Persistence;

/// <summary>Persists an organization's current payer association.</summary>
internal sealed class BillingOrganizationRecord
{
    /// <summary>Gets or sets the Identity organization identifier.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Gets or sets the associated local payer identifier.</summary>
    public Guid BillingAccountId { get; set; }
}
