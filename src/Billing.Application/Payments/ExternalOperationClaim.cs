namespace Billing.Application.Payments;

/// <summary>Contains a provider operation claim or previously recorded result.</summary>
/// <param name="Status">The claim outcome.</param>
/// <param name="LeaseId">The fencing identifier when the lease is acquired.</param>
/// <param name="ResultReference">The recorded provider identifier, if completed.</param>
/// <param name="ResultUrl">The recorded hosted URL, if applicable and completed.</param>
public sealed record ExternalOperationClaim(ExternalOperationClaimStatus Status, Guid? LeaseId = null,
    string? ResultReference = null, string? ResultUrl = null);
