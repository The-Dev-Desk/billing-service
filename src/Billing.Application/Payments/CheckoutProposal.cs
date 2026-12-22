using System.Text.Json.Serialization;
using Billing.Domain.Subscriptions;

namespace Billing.Application.Payments;

/// <summary>Describes the latest proposed Checkout allocation, not an entitlement or evidence of payment.</summary>
/// <param name="OperationId">The stable Checkout operation identifier.</param>
/// <param name="SessionRecorded">Whether a provider session has been recorded; false does not prove none exists.</param>
/// <param name="Items">The proposed organization-module seat purchases.</param>
public sealed record CheckoutProposal(Guid OperationId, bool SessionRecorded, IReadOnlyList<ModulePurchase> Items)
{
    /// <summary>Gets the previous session for an existing replacement attempt, without exposing it in proposal responses.</summary>
    [JsonIgnore]
    public string? PreviousSessionReference { get; init; }
}
