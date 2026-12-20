namespace Billing.Application.Features.BillingAccounts;

/// <summary>Contains one bounded page of organizations linked to a billing account.</summary>
/// <param name="OrganizationIds">The organization identifiers in this page.</param>
/// <param name="NextCursor">The last identifier to supply for the next page, or null when no more are currently reported.</param>
public sealed record BillingOrganizationPage(IReadOnlyList<Guid> OrganizationIds, Guid? NextCursor);
