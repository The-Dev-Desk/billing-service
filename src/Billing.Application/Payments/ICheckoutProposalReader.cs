namespace Billing.Application.Payments;

/// <summary>Reads the payer's latest journaled Checkout proposal.</summary>
public interface ICheckoutProposalReader
{
    /// <summary>Reads a proposed allocation without determining payment or access.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The proposal, or null if no operation exists.</returns>
    Task<CheckoutProposal?> FindAsync(Guid accountId, CancellationToken cancellationToken);
}
