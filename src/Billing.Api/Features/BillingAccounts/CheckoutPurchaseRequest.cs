namespace Billing.Api.Features.BillingAccounts;

/// <summary>Specifies the module and seats requested for an organization.</summary>
/// <param name="OrganizationId">The organization identifier.</param>
/// <param name="ModuleCode">The application-owned module code.</param>
/// <param name="Seats">The number of seats to purchase.</param>
internal sealed record CheckoutPurchaseRequest(Guid OrganizationId, string? ModuleCode, int Seats);
