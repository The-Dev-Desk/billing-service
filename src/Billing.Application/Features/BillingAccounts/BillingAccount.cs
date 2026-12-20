namespace Billing.Application.Features.BillingAccounts;

/// <summary>Identifies a payer and its administrative authority organization.</summary>
/// <param name="Id">The billing account identifier.</param>
/// <param name="AuthorityOrganizationId">The organization whose owner administers the payer.</param>
public sealed record BillingAccount(Guid Id, Guid AuthorityOrganizationId);
