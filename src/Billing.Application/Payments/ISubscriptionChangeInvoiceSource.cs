namespace Billing.Application.Payments;

/// <summary>Reads a correlated invoice from the payment provider after payer and organization authorization.</summary>
public interface ISubscriptionChangeInvoiceSource
{
    /// <summary>Reads the current provider state of an owned invoice for the recorded subscription.</summary>
    /// <param name="customerReference">The journaled provider customer.</param>
    /// <param name="subscriptionReference">The journaled provider subscription.</param>
    /// <param name="invoiceReference">The invoice reference from a verified event.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>A point-in-time invoice observation, not proof that the change applied.</returns>
    Task<SubscriptionChangeInvoice> GetAsync(string customerReference, string subscriptionReference, string invoiceReference, CancellationToken cancellationToken);
}
