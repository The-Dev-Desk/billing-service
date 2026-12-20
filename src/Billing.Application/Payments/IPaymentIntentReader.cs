namespace Billing.Application.Payments;

/// <summary>Reads provider payment intents for an already-authorized customer.</summary>
public interface IPaymentIntentReader
{
    /// <summary>Reads a bounded page of payment intents for a customer.</summary>
    /// <param name="customerReference">The authorized provider customer identifier.</param>
    /// <param name="startingAfter">The provider cursor, or null for the first page.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Current provider payment intent state.</returns>
    Task<PaymentIntentPage> ListAsync(string customerReference, string? startingAfter, CancellationToken cancellationToken);
}
