namespace Billing.Application.Payments;

/// <summary>Resumes an existing, currently authorized Checkout operation without creating a new attempt.</summary>
public sealed class CheckoutRecoveryService
{
    private readonly CheckoutProposalService proposals;
    private readonly CheckoutService checkout;

    /// <summary>Creates a Checkout recovery service.</summary>
    /// <param name="proposals">The authorized proposal reader.</param>
    /// <param name="checkout">The existing Checkout coordinator.</param>
    public CheckoutRecoveryService(CheckoutProposalService proposals, CheckoutService checkout)
    {
        this.proposals = proposals ?? throw new ArgumentNullException(nameof(proposals));
        this.checkout = checkout ?? throw new ArgumentNullException(nameof(checkout));
    }

    /// <summary>Resumes or replays the specified journaled operation using its existing purchases.</summary>
    /// <param name="accountId">The paying account.</param>
    /// <param name="operationId">The expected existing Checkout operation.</param>
    /// <param name="accessToken">The independently validated caller access token.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The hosted session, or null if the requested operation is not current.</returns>
    /// <remarks>A resumed session is not evidence of payment or entitlement.</remarks>
    public async Task<HostedSession?> ResumeAsync(Guid accountId, Guid operationId, string accessToken, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty)
            throw new ArgumentException("A checkout operation identifier is required.", nameof(operationId));
        var proposal = await proposals.GetAsync(accountId, accessToken, cancellationToken);
        if (proposal is null || proposal.OperationId != operationId)
            return null;

        return await checkout.ResumeAsync(accountId, operationId, proposal.Items, accessToken, proposal.PreviousSessionReference, cancellationToken);
    }
}
