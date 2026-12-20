namespace Billing.Application.Features.BillingAccounts;

/// <summary>Describes the result of linking an organization to a payer.</summary>
public enum OrganizationLinkResult
{
    /// <summary>The organization was linked by this request.</summary>
    Linked,

    /// <summary>The organization was already linked to this payer.</summary>
    AlreadyLinked,

    /// <summary>The organization is linked to a different payer.</summary>
    LinkedElsewhere
}
