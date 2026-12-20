namespace Billing.Api.Features.BillingAccounts;

/// <summary>Specifies the organization for a payer operation.</summary>
/// <param name="OrganizationId">The Identity organization identifier.</param>
internal sealed record OrganizationRequest(Guid OrganizationId);
