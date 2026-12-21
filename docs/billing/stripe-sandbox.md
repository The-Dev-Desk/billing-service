# Stripe sandbox setup

This guide configures a Stripe sandbox for the Billing API and local
development. It complements the [local development guide](contributing.md),
which documents the Identity, SQL, endpoint, and security prerequisites.

> **Development only.** Billing routes are opt-in and restricted to the
> Development environment. The current service is a foundation, not a complete
> billing or entitlement system. Use a dedicated Stripe sandbox and test data;
> never use live credentials or real customer data.

## What the API expects from Stripe

- The API creates Stripe-hosted subscription Checkout sessions from a
  server-configured catalog. There is no client application or built-in
  product/price catalog in this repository.
- Each application module code maps to a Stripe recurring `price_` ID. A
  price must be active, test-mode, licensed (per-unit rather than metered),
  and have no quantity transformation. Prices used together in one Checkout
  request must have the same currency and recurring interval/count.
- Product names, amounts, currency, interval, tax treatment, and the module
  codes are product decisions. Choose and review those before creating prices;
  the API does not validate commercial correctness, tax, or entitlement rules.
- The server uses a test-mode secret or restricted key. The API does not need
  a publishable key because it has no browser client.
- The webhook receiver expects signed test-mode events at
  `/v1/webhooks/stripe`. Stripe needs a publicly reachable HTTPS URL; it cannot
  deliver events directly to localhost. An HTTP 200 confirms inbox storage,
  not successful processing or payment.

## Create or select a sandbox

1. Sign in to the [Stripe Dashboard](https://dashboard.stripe.com/) and select
   **Sandboxes** (or create one from the account's sandbox controls). Use a
   dedicated sandbox for this project so test data and settings stay separate
   from live mode and other development work.
2. Keep the same sandbox selected while creating products, prices, API keys,
   and any optional customer-portal configuration. Sandbox resources and keys
   are not interchangeable with live-mode resources.
3. In **Product catalog → Add product**, create these development examples.
   Both prices must be active, standard per-unit recurring monthly prices in
   USD. Do not use metered usage or package/quantity transforms; Billing sends
   quantity as seats. These are examples, not recommendations for real
   pricing.

   | Product | Price | Module code | Price ID in this sandbox |
   | --- | ---: | --- | --- |
   | Reports - Sandbox | $10.00 USD/month | `reports` | `price_1Uox7CK3mjtdVYzQBTfLVhbo` |
   | Dashboard - Sandbox | $15.00 USD/month | `dashboard` | `price_1Uox8tK3mjtdVYzQA2WjcrP4` |

   Copy each active `price_...` ID, not its `prod_...` Product ID. These Price
   IDs belong to the configured sandbox only. If using another sandbox, create
   equivalent products there and substitute its Price IDs.
4. Do not put a price ID in a request body; the API resolves it from trusted
   server-side configuration. Prices used together in Checkout must share
   currency and billing interval/count.
5. In the sandbox's API keys settings, use a test secret key (`sk_test_...`)
   or a restricted test key (`rk_test_...`). Prefer the least permissions that
   support the selected routes. Checkout requires reading Prices and creating
   Customers and Checkout Sessions. Optional portal, subscription, invoice,
   payment-intent, refund, dispute, and webhook-reconciliation routes make
   additional Stripe reads or portal-session calls. Test the chosen
   permissions against the exact features enabled.

The current API's Development guard accepts only `sk_test_...` and
`rk_test_...` key prefixes. Stripe CLI-created temporary sandboxes can provide
an `rkcs_test_...` key, which this version of the API rejects; use a claimed
Dashboard sandbox with a supported test-key prefix instead.

See Stripe's official guides for [sandboxes](https://docs.stripe.com/sandboxes),
[API keys](https://docs.stripe.com/keys), and
[subscription Checkout](https://docs.stripe.com/billing/subscriptions/build-subscriptions).

## Configure a fresh clone for local Checkout

Clone the repository and move into its root:

```powershell
git clone https://github.com/The-Dev-Desk/billing-service.git
Set-Location .\billing-service
```

Install the .NET 10 SDK, then restore and build the solution:

```powershell
dotnet restore .\Billing.slnx
dotnet build .\Billing.slnx
```

The API project already has a User Secrets ID; do not run `user-secrets init`
for this project. Store secrets outside the repository using Visual Studio's
**Manage User Secrets** command or the `dotnet user-secrets` tool. Do not
commit keys or put them in `appsettings*.json`.

The local API also requires a dedicated migrated Billing database and the
Identity configuration described under **Optional development endpoints** in
the [local development guide](contributing.md). Before enabling payer routes,
ensure the database is migrated and Identity authorization is correctly
configured. The API does not apply migrations automatically.

Add the sandbox key and Checkout settings to the API project's user-secrets
JSON, preserving any existing settings. The following Price IDs are for the
sandbox configured above:

```json
{
  "Billing:Stripe:SecretKey": "<sandbox-test-secret-key>",
  "Billing:Accounts:Enabled": "true",
  "Billing:Checkout:Enabled": "true",
  "Billing:Checkout:SuccessUrl": "https://localhost:7228/health",
  "Billing:Checkout:CancelUrl": "https://localhost:7228/health",
  "Billing:Checkout:Prices:reports": "price_1Uox7CK3mjtdVYzQBTfLVhbo",
  "Billing:Checkout:Prices:dashboard": "price_1Uox8tK3mjtdVYzQA2WjcrP4"
}
```

The `/health` URLs are only local smoke-test landing pages: this API has no
customer-facing success page and the health check does not verify payment or
grant access. For an actual application, use trusted HTTPS success and cancel
URLs belonging to that application.

Start the API with its `https` Development profile:

```powershell
dotnet run --project .\src\Billing.Api\Billing.Api.csproj --launch-profile https
```

The API listens at `https://localhost:7228`. The connection string, Identity
issuer/audience/origin, MFA settings, and database migration are prerequisites
for payer routes; their exact setup and Checkout request shape are in the
[local development guide](contributing.md). An optional
`Billing:CheckoutValidation:Enabled=true` flag enables a non-mutating check of
configured prices. It requires the same payer routes and authorization, and
does not create Stripe resources.

To test end-to-end, use an authorized payer owner, link an organization to the
payer, configure its module price, and call the documented Checkout endpoint.
Creating a Checkout session is not payment confirmation or entitlement. Use
only Stripe test cards. For example, Stripe's standard test card is
`4242 4242 4242 4242`, expiration `12/34`, CVC `123`, and test ZIP `10001`.
No real money moves; never use a real card for this test.

## Configure the payment-method portal

In the sandbox, open **Settings → Billing → Customer portal** and create a
separate configuration named **Billing API - Payment Method Update**. Enable
only **Let customers update their payment methods**. Leave customer-information
updates, invoice viewing, subscription updates, cancellation, pause, and other
features off, then save. The configuration created for this sandbox is
`bpc_1UoxFHK3mjtdVYzQ9ZUMXBuu`. Use the configuration ID from your own sandbox
if you created a different one.

When enabling the API's payment-method portal route, add the configuration ID
and a trusted HTTPS return URL to API User Secrets:

```json
{
  "Billing:Portal:Configuration": "bpc_1UoxFHK3mjtdVYzQ9ZUMXBuu",
  "Billing:Portal:ReturnUrl": "https://localhost:7228/health"
}
```

The local API requires the portal feature and payer routes to be enabled, plus
the database and Identity prerequisites described in the
[local development guide](contributing.md). This API opens a restricted
payment-method-update flow; it does not offer general subscription changes.
Do not enable broader portal options as a workaround for Billing's
unimplemented module/seat-change workflow.

## Configure sandbox webhook delivery

For local development, Stripe CLI forwarding is an alternative to creating a
public HTTPS destination. Authenticate the CLI to the same sandbox as the API
key. Never put the key in command arguments, screenshots, logs, or chat. Start
the CLI forwarder first:

```powershell
stripe listen --latest --events checkout.session.completed,checkout.session.async_payment_succeeded,checkout.session.async_payment_failed,refund.created,refund.updated,refund.failed,charge.refund.updated,charge.dispute.created,charge.dispute.updated,charge.dispute.closed,charge.dispute.funds_withdrawn,charge.dispute.funds_reinstated --forward-to https://localhost:7228/v1/webhooks/stripe
```

The CLI displays a signing secret for its forwarding session. Set that value in
the API's User Secrets, configure the webhook settings below, and start the API;
a Dashboard destination
uses a different signing secret. Never share or commit either secret. The CLI's
latest event API version must match the version expected by the installed
Stripe.net SDK; recheck compatibility when updating either tool. Stop forwarding
when testing is finished. A CLI-generated fixture is not associated with a
Billing Checkout and cannot prove successful Checkout reconciliation.

Alternatively, create a Dashboard destination after the local API is running
and reachable through a public HTTPS tunnel. Point the destination to
`https://<your-tunnel-host>/v1/webhooks/stripe`; Stripe cannot call
`https://localhost:7228` directly. In the sandbox, open
**Developers / Workbench → Webhooks / Event destinations**, add a snapshot
event destination, and use API version `2026-12-16.endive` if prompted. Select:

```text
checkout.session.completed
checkout.session.async_payment_succeeded
checkout.session.async_payment_failed
refund.created
refund.updated
refund.failed
charge.refund.updated
charge.dispute.created
charge.dispute.updated
charge.dispute.closed
charge.dispute.funds_withdrawn
charge.dispute.funds_reinstated
```

Copy the destination's `whsec_...` signing secret into local User Secrets
under `Billing:Stripe:WebhookSecret`; never put it in this guide, source
control, or chat. Also set `Billing:Webhooks:Enabled=true` and
`Billing:Stripe:LiveMode=false`. Webhook ingestion and processing require the
migrated Billing database and relevant account/processing features to be
enabled. The worker handles only the event types described in the
[local development guide](contributing.md); a webhook acknowledgement is not
confirmation of payment or entitlement.

## Subscription-change sandbox observations

On 2026-12-20, isolated test customers were used to exercise Stripe directly
with API version `2026-12-16.endive`, not through a Billing mutation endpoint:

- Adding a second recurring product with `pending_if_incomplete` and
  `always_invoice` produced a paid test invoice and two subscription items.
  Repeating the same request with the same idempotency key returned the same
  invoice reference.
- An invoice preview using `always_invoice` succeeded before that update
  without changing the subscription items or its latest invoice. It is an
  estimate, not a reservation or guarantee of the eventual charge.
- After switching to Stripe's `pm_card_chargeCustomerFail` test payment
  method, a quantity increase returned a pending update while the current
  quantity remained unchanged. The pending metadata included the submitted
  operation marker.
- Paying that pending test invoice with the successful test payment method
  cleared the pending update, applied the quantity, and placed the marker in
  the subscription metadata.
- In a subsequent test of the same scenarios, the Events API returned an
  `invoice.created` event carrying the submission idempotency key for each
  change, and a `customer.subscription.updated` event carrying the key for
  the paid change. After recovery, it also returned `invoice.paid` and
  `customer.subscription.pending_update_applied` events. In that run, the
  applied event did not carry the original submission key.
- On 2026-12-21, a newly created, paid one-item subscription's initial invoice
  contained a non-proration line with the matching subscription item and price,
  integer and decimal quantities, and the same period as the subscription item.
  In the same test, the paid invoice for adding a second item contained one
  proration line matching that item's price, quantity, and period end.
  The recovered quantity increase produced a credit line for the original
  quantity and a debit line for the new quantity, both tied to the same item.
  An unregistered test-mode reader separately retrieved the invoice and its
  complete line page in these scenarios. It refuses more than 100 lines or an
  incomplete page; the separate provider reads are not atomic.
  Stripe [documents invoice line periods and pagination](https://docs.stripe.com/api/invoice-line-item/object);
  this single observation does not establish how to reconcile prorations,
  later changes, refunds, or multiple invoice pages.
- In a further synthetic run, the current-invoice reader returned a hosted
  HTTPS page for the declined change's open invoice and withheld the page
  after that invoice was paid. This is a point-in-time Stripe observation,
  not proof that the corresponding allocation was applied or authorized.

These observations do not prove that a later operation was authorized, paid,
or caused by Billing. Metadata is mutable and provider state can change. They
are not a guarantee of event correlation, ordering, delivery, or timing in other
scenarios. A request key alone is not sufficient to release a journal fence or
grant access; even a pending update being applied does not always prove payment.
The test queries the Events API, not Billing's signed webhook receiver. These
observations do not test the Billing API's mutation, Checkout, portal, webhook processing,
or entitlement enforcement, all of which still require their own end-to-end
verification. Synthetic customers were deleted after the tests; Stripe can
retain associated test invoices or other sandbox artifacts. Stripe documents
that ordinary decline cards cannot be attached to a customer; use its
[decline-after-attaching test method](https://docs.stripe.com/testing) when
reproducing a failed charge on an existing subscription.

An opt-in integration test exercises Billing's invoice preview and existing,
unexposed Stripe change submitter against the sandbox, including the same paid,
declined, and recovered paths and bounded polling for the observed events. The
test fails if its recent, account-wide event page exceeds 100 results or the
events are not visible within the polling window; use a quiet dedicated sandbox.
It is skipped in ordinary builds and CI. Before test discovery, provide these
process-level environment variables through a trusted local method:

- `BILLING_STRIPE_SANDBOX_TESTS`: `true` to opt in.
- `BILLING_STRIPE_SANDBOX_KEY`: a full `sk_test_` key for a dedicated sandbox.
- `BILLING_STRIPE_SANDBOX_PRICE_ONE` and `BILLING_STRIPE_SANDBOX_PRICE_TWO`:
  two distinct compatible recurring licensed sandbox prices with positive
  amounts that produce an immediate charge; free trials, credits, or discounts
  can prevent the declined-payment scenario from being exercised.

Do not put the key in shell history, source files, screenshots, logs, or chat.
Run only the sandbox category and verify the test **passes**, not merely skips:

```powershell
dotnet test .\tests\Billing.IntegrationTests\Billing.IntegrationTests.csproj --filter "Category=StripeSandbox"
```

The test creates a synthetic customer, payment methods, subscription, and test
invoices. It attempts to delete the customer even on failure; Stripe may retain
invoices or other test artifacts. If creation or cleanup fails, the sanitized
error includes a random probe marker that can help locate the synthetic customer
in the sandbox. Never delete unrelated data. Unset the process environment
variables after the test. This does not expose a change endpoint, resolve the
journal, grant access, or verify the authorized Checkout and webhook lifecycle.

## Keep these features off

- Leave Checkout recovery off; the current replacement flow rejects
  recovery-enabled sessions.
- Entitlements are optional to experiment with, but Billing does not consume
  or enforce them.
- Leave automatic tax and live-mode settings unchanged until tax and
  production policies are decided.
- Do not use live API keys, live webhook destinations, or real payment cards
  for local development.

## Fresh-clone checklist

- [ ] Use a dedicated Stripe sandbox, not live mode.
- [ ] Create or verify the two sandbox products/prices and map `reports` and
      `dashboard` to their Price IDs.
- [ ] Create the payment-method-only portal configuration; keep all other
      customer portal features off.
- [ ] Keep test API keys and webhook signing secrets in local User Secrets.
- [ ] Configure and migrate a dedicated local Billing database and Identity
      development settings before enabling payer routes.
- [ ] Start the HTTPS Development profile and, when needed, create a
      dashboard event destination using a public HTTPS tunnel.
- [ ] Leave production billing, live keys, and real customer data out of this
      development setup.
