# Billing service

A .NET minimal API foundation for managing subscriptions to The Dev Desk SaaS
products. The intended payment provider is Stripe; the service is organized
around the existing API, application, domain, and infrastructure projects.
There is no client application in this repository; billing and subscription UI
work is planned for Identity's existing web application.

> **Not production-ready.** A Stripe adapter and SQL persistence foundation
> exist, including opt-in test-mode Checkout, payment-method update, subscription,
> invoice, invoice-payment, payment-intent, refund, and dispute query workflows. These and the payer and webhook endpoints are available only in Development.
> Test-mode expired-session replacement, a restricted cancellation flow, and an optional worker for selected
> Checkout completion, refund, and dispute events are available. Complete payment reconciliation,
> subscription changes, seat enforcement, and entitlements are not implemented. A separate test-mode invoice preview does not apply changes;
> an opt-in change-status query only reads journaled attempts and does not establish payment or application.
> Do not use this service for real customers or payment data.

## Get started

Install the .NET 10 SDK, then from the repository root:

```powershell
dotnet restore .\Billing.slnx
dotnet build .\Billing.slnx
dotnet test .\Billing.slnx
dotnet run --project .\src\Billing.Api\Billing.Api.csproj --launch-profile https
```

The development API listens on `https://localhost:7228`. `/health` is a
process liveness check only; it does not check Stripe or a database. The
optional Development-only `/health/database` probe checks database connectivity,
not billing readiness. The OpenAPI document is available at `/openapi/v1.json`
in Development.
Integration tests use a disposable SQL Server container and require Docker.
The payer, Checkout, portal, subscription-query, invoice-query, payment-intent-query, refund-query, dispute-query, and webhook endpoints are disabled by default; their configuration
and limitations are described in the [development guide](docs/billing/contributing.md).
The [Stripe sandbox setup guide](docs/billing/stripe-sandbox.md) covers creating
test prices and forwarding webhooks to localhost. The development guide also
covers local sandbox secrets and an opt-in, non-mutating Checkout price
validation endpoint. No real Stripe account is needed to run the test suite.

## Documentation

- [Overview](docs/index.md)
- [Architecture and release requirements](docs/billing/architecture.md)
- [Implementation roadmap](docs/billing/implementation-roadmap.md)
- [Stripe sandbox setup](docs/billing/stripe-sandbox.md)
- [Azure development deployment](docs/billing/azure-development.md)
- [Local development and contributions](docs/billing/contributing.md)

The documentation site uses Zensical, like Identity. See the contribution
guide for build and hosting instructions. The Azure development API is an
internal, liveness-only deployment; Billing integration is not yet verified.

## Security

Do not commit credentials, API keys, webhook signing secrets, real customer
information, or database credentials. Use .NET user secrets for local
sensitive configuration and a managed secret store for deployed environments.
Each clone must use its own authorized Identity, Stripe sandbox, databases, and
Azure resources; do not reuse another developer's environment or identifiers.
