namespace Billing.Application.Payments;

/// <summary>Validates configured provider prices before creating a new Checkout session.</summary>
public interface ICheckoutPriceValidator
{
    /// <summary>Checks that the distinct provider prices support compatible recurring licensed quantities.</summary>
    /// <param name="priceReferences">The configured provider price identifiers.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes after validation.</returns>
    /// <exception cref="CheckoutPriceConfigurationException">The provider prices are unsafe or incompatible.</exception>
    Task ValidateAsync(IReadOnlyCollection<string> priceReferences, CancellationToken cancellationToken);
}
