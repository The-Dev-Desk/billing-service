using Billing.Application.Payments;
using Billing.Domain.Subscriptions;
using Stripe;
using Checkout = Stripe.Checkout;
using Portal = Stripe.BillingPortal;
using static Billing.Infrastructure.Payments.StripeOperationHelpers;

namespace Billing.Infrastructure.Payments;

/// <summary>Uses the official Stripe SDK to create customers and hosted sessions.</summary>
/// <remarks>This adapter does not authorize users or persist operations; its callers must do both.</remarks>
public sealed class StripePaymentGateway : IPaymentGateway
{
    private static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(20);
    private readonly IStripeClient client;

    /// <summary>Creates a gateway using an explicitly configured Stripe client.</summary>
    /// <param name="client">The Stripe client for the intended account and environment.</param>
    /// <exception cref="ArgumentNullException">The client is null.</exception>
    public StripePaymentGateway(IStripeClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public async Task<string> CreateCustomerAsync(Guid billingAccountId, Guid operationId, CancellationToken cancellationToken)
    {
        ValidateIdentifiers(billingAccountId, operationId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        var customer = await new CustomerService(client).CreateAsync(new CustomerCreateOptions
        {
            Metadata = OperationMetadata(billingAccountId, operationId)
        }, Request("customer", billingAccountId, operationId), timeout.Token);

        return RequireReference(customer.Id, "customer");
    }

    /// <inheritdoc />
    public async Task<HostedSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateIdentifiers(request.BillingAccountId, request.OperationId);
        RequireInput(request.CustomerReference, nameof(request.CustomerReference));
        ValidateUrl(request.SuccessUrl, nameof(request.SuccessUrl));
        ValidateUrl(request.CancelUrl, nameof(request.CancelUrl));
        if (request.Items is null || request.Items.Count == 0 || request.Items.Count > CheckoutDraft.MaximumItems ||
            request.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.PriceReference) || item.Quantity <= 0))
            throw new ArgumentException("A checkout requires valid recurring prices and positive seat quantities.", nameof(request));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        var session = await new Checkout.SessionService(client).CreateAsync(new Checkout.SessionCreateOptions
        {
            Mode = "subscription",
            Customer = request.CustomerReference,
            ClientReferenceId = request.BillingAccountId.ToString("D"),
            SuccessUrl = request.SuccessUrl.OriginalString,
            CancelUrl = request.CancelUrl.OriginalString,
            Metadata = OperationMetadata(request.BillingAccountId, request.OperationId),
            SubscriptionData = new Checkout.SessionSubscriptionDataOptions
            {
                Metadata = OperationMetadata(request.BillingAccountId, request.OperationId)
            },
            LineItems = request.Items.Select(item => new Checkout.SessionLineItemOptions
            {
                Price = item.PriceReference,
                Quantity = item.Quantity
            }).ToList()
        }, Request("checkout", request.BillingAccountId, request.OperationId), timeout.Token);

        return Hosted(session.Id, session.Url);
    }

    /// <inheritdoc />
    public async Task<HostedSession> CreatePortalAsync(Guid billingAccountId, Guid operationId, string customerReference,
        string portalConfigurationReference, Uri returnUrl, CancellationToken cancellationToken)
    {
        ValidateIdentifiers(billingAccountId, operationId);
        RequireInput(customerReference, nameof(customerReference));
        RequireInput(portalConfigurationReference, nameof(portalConfigurationReference));
        ValidateUrl(returnUrl, nameof(returnUrl));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderTimeout);
        var session = await new Portal.SessionService(client).CreateAsync(new Portal.SessionCreateOptions
        {
            Customer = customerReference,
            Configuration = portalConfigurationReference,
            ReturnUrl = returnUrl.OriginalString,
            FlowData = new Portal.SessionFlowDataOptions
            {
                Type = "payment_method_update",
                AfterCompletion = new Portal.SessionFlowDataAfterCompletionOptions
                {
                    Type = "redirect",
                    Redirect = new Portal.SessionFlowDataAfterCompletionRedirectOptions { ReturnUrl = returnUrl.OriginalString }
                }
            }
        }, Request("portal", billingAccountId, operationId), timeout.Token);

        return Hosted(session.Id, session.Url);
    }

}
