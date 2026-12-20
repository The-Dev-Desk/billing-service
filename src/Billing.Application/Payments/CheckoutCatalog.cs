namespace Billing.Application.Payments;

/// <summary>Contains trusted, server-configured checkout prices and redirects.</summary>
public sealed class CheckoutCatalog
{
    private readonly Dictionary<string, string> prices;
    private readonly IReadOnlyList<string> moduleCodes;

    /// <summary>Creates a catalog from reviewed provider prices and HTTPS redirects.</summary>
    /// <param name="prices">Module codes and their configured Stripe recurring-price identifiers.</param>
    /// <param name="successUrl">The trusted checkout success URL.</param>
    /// <param name="cancelUrl">The trusted checkout cancellation URL.</param>
    /// <exception cref="ArgumentException">The prices or URLs are invalid.</exception>
    public CheckoutCatalog(IEnumerable<KeyValuePair<string, string>> prices, Uri successUrl, Uri cancelUrl)
    {
        ArgumentNullException.ThrowIfNull(prices);
        this.prices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (module, price) in prices)
        {
            if (string.IsNullOrWhiteSpace(module) || module != module.Trim() || module.Length > 100 ||
                string.IsNullOrWhiteSpace(price) || !ProviderCursor.IsValid(price, "price_") || !this.prices.TryAdd(module, price))
                throw new ArgumentException("Checkout requires unique module codes and valid configured price references.", nameof(prices));
        }
        if (this.prices.Count == 0)
            throw new ArgumentException("At least one configured module price is required.", nameof(prices));
        moduleCodes = Array.AsReadOnly(this.prices.Keys.OrderBy(code => code, StringComparer.Ordinal).ToArray());
        ValidateUrl(successUrl, nameof(successUrl));
        ValidateUrl(cancelUrl, nameof(cancelUrl));
        SuccessUrl = successUrl;
        CancelUrl = cancelUrl;
    }

    /// <summary>Gets the trusted success redirect.</summary>
    public Uri SuccessUrl { get; }

    /// <summary>Gets the trusted cancellation redirect.</summary>
    public Uri CancelUrl { get; }

    /// <summary>Resolves an application module to its configured provider price.</summary>
    /// <param name="moduleCode">The application-owned module identifier.</param>
    /// <returns>The configured price reference.</returns>
    /// <exception cref="ModuleNotAvailableException">The module is not in the configured catalog.</exception>
    public string ResolvePrice(string moduleCode) => prices.TryGetValue(moduleCode, out var price)
        ? price : throw new ModuleNotAvailableException();

    /// <summary>Reads a bounded page of application module codes without exposing provider prices.</summary>
    /// <param name="startingAfter">The prior module-code cursor, or null for the first page.</param>
    /// <returns>A page from the configuration snapshot, not an availability or price guarantee.</returns>
    public CheckoutModulePage ListModules(string? startingAfter)
    {
        if (!IsValidModuleCursor(startingAfter))
            throw new ArgumentException("The module cursor is invalid.", nameof(startingAfter));
        var matches = moduleCodes.Where(code => startingAfter is null || StringComparer.Ordinal.Compare(code, startingAfter) > 0)
            .Take(21).ToArray();
        var page = matches.Take(20).ToArray();
        return new CheckoutModulePage(page, matches.Length > 20 ? page[^1] : null);
    }

    /// <summary>Checks an optional module-code pagination cursor.</summary>
    /// <param name="value">The optional cursor.</param>
    /// <returns>Whether the cursor is valid.</returns>
    public static bool IsValidModuleCursor(string? value) => value is null ||
        (!string.IsNullOrWhiteSpace(value) && value == value.Trim() && value.Length <= 100);

    private static void ValidateUrl(Uri value, string name)
    {
        if (value is null || !value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(value.UserInfo) || value.OriginalString.Length > 2048)
            throw new ArgumentException("A trusted absolute HTTPS URL of at most 2048 characters is required.", name);
    }
}
