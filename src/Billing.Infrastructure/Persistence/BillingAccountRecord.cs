namespace Billing.Infrastructure.Persistence;

/// <summary>Persists a payer and its optional Stripe customer association.</summary>
internal sealed class BillingAccountRecord
{
    /// <summary>Gets or sets the local payer identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the organization whose owner may administer this payer.</summary>
    public Guid AuthorityOrganizationId { get; set; }

    /// <summary>Gets or sets the Stripe customer identifier after confirmed creation.</summary>
    public string? CustomerReference { get; set; }

    /// <summary>Gets or sets the database-generated optimistic concurrency token.</summary>
    public byte[] Version { get; set; } = [];
}
