# Billing service

Billing is a planned .NET API for subscriptions to The Dev Desk products. It
will use Stripe for payment processing. The billing and subscription UI is
planned in Identity's web application, not this repository.

**Status:** Foundation only. Test-mode Checkout, payment-method updates,
read-only subscription, invoice, invoice-payment, payment-intent, refund, and dispute queries, a restricted cancellation flow,
webhook ingestion, and limited Checkout completion, refund, and dispute event reconciliation
can be enabled in Development. A non-mutating subscription-change invoice preview
is also available behind a separate test-mode gate. Complete payment reconciliation, subscription
changes, seat enforcement, and entitlements
are not implemented. Do not use with real customers or data.

- [Architecture and release requirements](billing/architecture.md)
- [Implementation roadmap](billing/implementation-roadmap.md)
- [Stripe sandbox setup](billing/stripe-sandbox.md)
- [Azure development deployment](billing/azure-development.md)
- [Local development and contributions](billing/contributing.md)
