# Local development and contributions

## Projects

| Location | Responsibility |
|---|---|
| `src/Billing.Api` | Minimal API and feature endpoints |
| `src/Billing.Application` | Use cases and provider-neutral ports |
| `src/Billing.Domain` | Domain rules without infrastructure dependencies |
| `src/Billing.Infrastructure` | Persistence and provider adapters |
| `tests/Billing.UnitTests` | Domain and application unit tests |
| `tests/Billing.IntegrationTests` | API and infrastructure integration tests |

Use feature folders within the relevant boundary. Keep shared types at the
narrowest useful scope and follow Identity's direct-service approach rather
than adding a mediator by default. Update tests and documentation with behavior.

## Formatting and XML documentation

The root `.editorconfig` mirrors Identity's applicable formatting rules.
`Directory.Build.props` generates XML documentation and treats missing public
or protected documentation and malformed XML documentation as build errors.
Also document internal types and members, which CS1591 does not enforce.
Document constructors, parameters, return values, enum members, and other
applicable public, protected, and internal API surface. Use `inheritdoc` when
an implementation shares an existing contract.

## Build and test

Install the .NET 10 SDK and run `dotnet build .\Billing.slnx` and
`dotnet test .\Billing.slnx` from the repository root. Integration tests need
Docker with Linux containers; they start a disposable SQL Server. See the root
README for startup. The default API does not connect to SQL or Stripe.

CI also builds the API's Dockerfile and starts an isolated container in
Production configuration. It checks liveness, verifies Development-only
OpenAPI and billing routes are unavailable, and confirms the process runs as a
non-root user. This smoke check does not connect to Stripe or SQL, establish
readiness, publish an image, or deploy Azure resources.

The migrations are in `src/Billing.Infrastructure/Persistence/Migrations`.
For EF migration commands, install a compatible `dotnet-ef` tool and set the
`BILLING_MIGRATIONS_CONNECTION` environment variable from a secure local
source. Target a dedicated Billing database, not Identity's database. Review
the target, migration, credentials, and backup before applying migrations; the
API does not apply them automatically. The webhook inbox contains original
payloads that may include customer information. Restrict database access and
establish retention and deletion policies before use.

The initial migration is a clean baseline for a fresh development database; it
does not upgrade databases created with the earlier undeployed migration history.
Do not clear existing data to make a migration succeed.

`infra/Dockerfile.migrate` builds a separate, non-root EF migration bundle, as
in Identity. From the repository root, `bash scripts/test-migration-image.sh`
builds the image and verifies it against a disposable Docker SQL Server. The
test requires Docker, Bash, and OpenSSL; it does not connect to Azure or an
existing database. CI runs the same test. The image requires
`BILLING_MIGRATIONS_CONNECTION` at runtime and does not embed credentials.

The image is an artifact, not a deployment workflow. Before using it against a
real environment, establish and approve the immutable image, target database,
least-privilege migration identity, backup and restore plan, network access, and
separate protected migration workflow. Do not pass connection strings as
command-line arguments or store them in the image. No production migration is
automated or authorized by this smoke test.

## Local sandbox secrets

For a step-by-step Stripe sandbox, test-price, and local webhook-forwarding
setup, see the [Stripe sandbox setup guide](stripe-sandbox.md).

The API project already has a User Secrets ID. In Visual Studio, right-click
`Billing.Api` and select **Manage User Secrets**. Add the following entries to
the existing user-secrets JSON, preserving any other entries. Replace the
placeholders locally; do not put real values in this repository or share them
in chat.

```json
{
  "ConnectionStrings:Billing": "<dedicated-local-billing-connection-string>",
  "Billing:Stripe:SecretKey": "<stripe-sandbox-test-secret-or-restricted-key>"
}
```

Use the sandbox's `sk_test_` or `rk_test_` key, never a live key. For webhook
testing, also add `Billing:Stripe:WebhookSecret` with the signing secret for the
specific sandbox endpoint or local forwarding session; this is separate from the
API key. Other Identity and feature settings described below are still required.
Adding a key does not enable any route, migrate the database, or initiate a
Stripe request. Run the API with the local `https` project profile so it starts
in Development and loads its user secrets. Do not assume the Docker profile has
access to the host user's secrets.

[.NET User Secrets](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0)
are stored outside the repository but **are not encrypted**. Use only a trusted
development profile and test data, restrict local machine access, and use an
appropriate managed secret store for deployed environments. The
`dotnet user-secrets list` command prints secret values; do not include its
output in logs, screenshots, issue reports, or chat.

The project User Secrets ID is shared by checkouts of this repository under the
same OS user account. Cloning does not copy secret values, but another checkout
on the same account can read the existing store. Use separate OS accounts or
explicitly isolated secure configuration for independent environments, and
verify the target before enabling routes or running migrations.

## Optional development endpoints

These routes are disabled by default and fail startup if enabled outside the
Development environment. They are for test data only and are omitted from
OpenAPI while the contracts are evolving. Checkout can create Stripe test-mode
subscriptions, but the service does not process payments or activate entitlements.

For a database connectivity probe, set `Billing:DatabaseHealth:Enabled=true`
and configure `ConnectionStrings:Billing` from a secure local source. The
unauthenticated `GET /health/database` returns `Healthy` (200) or `Unhealthy`
(503) without connection details; use it only on a trusted development network.
The probe has a four-second timeout and is disabled by default. It checks SQL
connectivity only, not migrations, permissions for every operation, Stripe,
Identity, webhook processing, or billing readiness. `/health` remains a separate
process liveness check and does not depend on SQL.

To enable payer routes, configure a dedicated migrated Billing database via
`ConnectionStrings:Billing`, set `Billing:Accounts:Enabled=true`, and provide:

- `Billing:Identity:Authority`: the trusted HTTPS Auth0 issuer origin ending
  in `/`.
- `Billing:Identity:Audience`: the API audience accepted by both services.
- `Billing:Identity:Origin`: the trusted HTTPS Identity API origin ending in `/`.
- `Billing:Identity:MfaClaimNamespace` and `Billing:Identity:AllowedClients`:
  the same MFA claim namespace and allowed human client IDs configured in
  Identity as `Iam:TenantMfaClaimNamespace` and `Iam:TenantMfaAllowedClients`.

Identity must have IAM and tenant MFA enforcement enabled. Billing validates
the bearer token and recent MFA evidence, then calls Identity to check tenant
access and owner role. `POST /v1/billing-accounts` accepts
`{"organizationId":"<guid>"}` and returns the payer; a repeated request for the
authority organization returns the same payer. The endpoint
`GET /v1/billing-accounts/{accountId}` returns the payer identifier and its
authority organization only when the caller currently owns that authority
organization; a missing or inaccessible payer returns 404. This read does not
establish entitlement or payment status. The endpoint
`GET /v1/billing-accounts/by-organization/{organizationId}` discovers an
existing payer for a linked organization without creating an account or link.
The caller must currently own both the requested organization and the payer's
authority organization. An unlinked or inaccessible organization returns 404,
and the response is not cached. Identity checks and the Billing lookup are not
atomic; this does not establish a subscription, payment, or entitlement.
The endpoint
`POST /v1/billing-accounts/{accountId}/organizations` accepts the same body
and requires the caller to own both organizations. It returns 204 on creation
or an identical retry, 404 for inaccessible accounts, and 409 if the
organization is already linked elsewhere. There is no unlink or authority
transfer yet.

`GET /v1/billing-accounts/{accountId}/organizations` returns up to 20 linked
organization IDs and a nullable `nextCursor`. To request another page, pass the
cursor as `?after=<guid>`. Each request requires current ownership of the payer's
authority organization and every organization on that page; an inaccessible
account or organization returns 404 without a partial page. The response is not
cached. Paging is not a snapshot: concurrent links may not appear in a traversal
already underway, and Identity checks are not atomic with Billing reads.
The list does not establish subscriptions, paid seats, or entitlements.

To enable test-mode Checkout, first enable the payer routes, then configure:

- `Billing:Checkout:Enabled=true` and `Billing:Stripe:SecretKey` as a Stripe
  test-mode secret or restricted key. Never use a live key or commit the key.
- `Billing:Checkout:SuccessUrl` and `Billing:Checkout:CancelUrl` as trusted
  absolute HTTPS URLs without embedded credentials.
- `Billing:Checkout:Prices:<module-code>` as the corresponding Stripe test-mode
	recurring price ID, for each module. Configure the Stripe key with permission
  to retrieve prices. Before creating a session, the service checks that each
  distinct price is active, test-mode, recurring, licensed (not metered), and
  has no quantity transformation; all prices must have the same currency and
  billing interval. This conservative policy deliberately rejects mixed intervals
  and transformed quantities. Stripe remains authoritative and prices can
  change after validation. Review the actual amounts, tiers, currency, tax
  behavior, and proration policy separately; the check does not validate them.

With Checkout enabled, an authorized payer owner can read configured module
codes at `GET /v1/billing-accounts/{accountId}/checkout/modules`. The uncached
response returns at most 20 codes in ordinal order and a nullable `nextCursor`;
pass the URL-encoded cursor as `?startingAfter=<cursor>` for the next page.
It reads the configuration snapshot loaded when the application starts and
does not contact Stripe. It does not expose price IDs, amounts, names, taxes,
or billing intervals, and does not guarantee a price is active or purchasable.
It is not a quote, purchase, or entitlement. Configuration changes after an
application restart may change pagination results.

For a non-mutating sandbox readiness check, additionally set
`Billing:CheckoutValidation:Enabled=true` and send
`POST /v1/billing-accounts/{accountId}/checkout/validate` with the same JSON
body as Checkout. The caller must pass the same bearer-token, MFA, payer,
organization-ownership, and organization-link checks. The endpoint resolves
prices from the server configuration and retrieves each distinct price from
Stripe with a 20-second overall provider timeout. It requires price-read
permission, but no idempotency key. A 204 response means only that the prices
passed the checks above at that time. Incompatible prices return 503; other
provider failures can return 502 or 503. It does not create a Stripe customer,
session, invoice, or subscription, and does not journal an operation, charge a
payment method, reserve prices, or grant access. It does not verify permissions
for customer or Checkout creation. The route is separately disabled by default
and requires Checkout and payer routes to be enabled in Development.

An authorized payer owner can send `POST /v1/billing-accounts/{accountId}/checkout`
with a single `Idempotency-Key` header containing a nonempty GUID and a JSON
body such as `{"items":[{"organizationId":"<guid>","moduleCode":"reports","seats":2}]}`.
Each organization must already be linked to the payer and be owned by the caller.
Prices and redirect URLs are selected by the server, not by the request. The
service combines quantities for matching Stripe price IDs across organizations;
the journal retains the proposed organization and module allocation. This is
not yet an entitlement or seat-accounting system. The
response contains a Stripe-hosted session reference and URL; session creation
does **not** establish payment, subscription state, or an entitlement.
An invalid, missing, or incompatible configured price returns 503 without
creating a Checkout session. Other provider failures can return 502 or 503.
Validation happens after the customer and Checkout operation are journaled.
For an incompatible price, the service releases the Checkout lease before
returning the error, so the same idempotency key and parameters can be retried
after the configured prices are corrected. If releasing the lease fails or the
request is interrupted, the lease may remain until it expires. The operation
still retains its original price IDs, URLs, and purchase parameters: changing
them or using a different key conflicts and requires reconciliation. An
uncertain Checkout provider call retains its lease and must not be treated as
proof that no session exists.
Completed session replays do not depend on revalidating current prices.
Customer, Checkout, and payment-method session creation, Checkout status reads,
and the replacement safety check each have a 20-second Stripe request deadline.
A timeout returns 503 when the caller has not canceled;
it does not establish whether Stripe created an object. For Checkout, preserve
the original idempotency key and parameters and follow the journal's retry or
reconciliation outcome rather than starting a different attempt.

An authorized caller can read the latest journaled draft at
`GET /v1/billing-accounts/{accountId}/checkout/proposal`. The caller must still
own the payer's authority organization and each organization in the proposal,
and each organization must remain linked to the payer. The response includes
the operation ID, proposed organization/module seat counts, and whether a
session reference was recorded; it excludes provider price IDs and redirect
URLs. A false `sessionRecorded` value does not prove that Stripe created no
session. This is the request as journaled, not a current subscription
allocation, payment confirmation, billable-user count, or entitlement. Malformed
journal entries are rejected rather than inferred.

After reviewing that proposal, an authorized payer owner can explicitly call
`POST /v1/billing-accounts/{accountId}/checkout/operations/{operationId}/resume`
without a request body or a new idempotency key. The operation ID must match
the current proposal. The API rechecks payer and organization authority and
reuses the journaled purchases and operation ID, including the original
replacement reference when applicable. It requires an existing recorded
customer and atomically claims only the current Checkout operation; if the
operation changes or disappears during recovery, it returns a conflict rather
than creating or replacing it. It reuses the existing Checkout lease,
provider idempotency, and replacement checks; it does not start a different
attempt. The response is a sensitive hosted session URL and is not cached.

A missing or inaccessible proposal, or a stale operation ID, returns 404; this
does not prove that no customer or provider session exists. An active lease
returns 409 with `Retry-After`, and an uncertain operation outside the 23-hour
retry window requires reconciliation. Changes to the configured prices or
redirect URLs can make the original request conflict; do not start a different
attempt to work around that conflict. A returned session does not prove payment,
reconciliation, or entitlement.

With Checkout enabled, an authorized payer owner can call
`GET /v1/billing-accounts/{accountId}/checkout` to read the recorded current
session's current Stripe status. The API checks that the test-mode subscription
session belongs to the payer's journaled customer and returns its reference,
`status`, `paymentStatus`, and optional `subscriptionReference`. It returns
404 if no session has been recorded or the payer is inaccessible, and 409 if
the Stripe customer is not ready. An unrecorded session can still exist in
Stripe after an uncertain provider operation; a 404 does not establish that no
session was created. The response is not cached. A session can be
complete while payment is still pending, and its status does not establish an
organization allocation or entitlement; later payment changes require separate
reconciliation. See the [Stripe Checkout Session reference](https://docs.stripe.com/api/checkout/sessions/object).

Only one current Checkout operation is permitted per payer. Retrying the same
GUID and purchase parameters replays the recorded session; changed parameters or
a new GUID conflict. An in-flight operation may return 409 with `Retry-After`;
an uncertain operation older than 23 hours requires manual reconciliation.

After a recorded test-mode session expires, an authorized payer owner may call
`POST /v1/billing-accounts/{accountId}/checkout/replacements/{previousReference}`
with a new `Idempotency-Key` GUID and the same JSON shape as Checkout. Current
organization ownership and links are checked again, and the proposed purchases
may change. The service requires Stripe to return an expired, unpaid subscription
session for the payer's journaled customer, with no subscription and no enabled
Checkout recovery path. Missing or unsafe provider data fails closed. It then
atomically retires the old operation and claims a new one; concurrent replacement
attempts cannot both claim it. Retired Checkout operation IDs cannot be reused
for another Checkout attempt on that payer. Retrying
the replacement with its original key, previous reference, and identical
server-resolved parameters replays the result or resumes a safe retry. An
uncertain provider call remains subject to the 23-hour limit. This does not
recover unrecorded sessions or prevent subscriptions created independently in
Stripe; a cancelled browser flow is not sufficient until its session expires.
This development-only flow is not a production duplicate-subscription guarantee.
Stored session URLs, retired request data, and webhook payloads require
restricted database access and a retention policy.

For a test-mode payment-method update flow, enable payer routes and set
`Billing:Portal:Enabled=true`, `Billing:Stripe:SecretKey` to a test key,
`Billing:Portal:Configuration` to a reviewed test-mode Stripe portal
configuration ID, and `Billing:Portal:ReturnUrl` to a trusted absolute HTTPS
URL. Enable payment-method updates in that Stripe configuration. Configure
the portal conservatively: subscription updates, cancellation, and other
features must not be used as substitutes for the missing Billing lifecycle.
Use a separate reviewed portal configuration for the cancellation flow below.

`POST /v1/billing-accounts/{accountId}/payment-method-session` requires the
same authenticated payer authority as Checkout and no request body. It returns
404 for an inaccessible payer and 409 until a completed Stripe customer exists.
The session is a Stripe payment-method update deep link with navigation to the
rest of the portal hidden and a redirect after completion. Each request creates
a new short-lived session; it does not replay an `Idempotency-Key` and its URL
must be treated as a sensitive bearer link. The Stripe flow updates the
customer's default payment method; subscription-specific payment settings may
override it. A session does not prove that the method was updated or that an
invoice was paid. No subscription-change or seat-change portal is exposed.

For a separate **test-mode only** cancellation flow, enable payer routes, set
`Billing:Cancellation:Enabled=true`, configure `Billing:Stripe:SecretKey` as a
test key, and set `Billing:Cancellation:Configuration` to a reviewed test-mode
portal configuration ID and `Billing:Cancellation:ReturnUrl` to a trusted HTTPS
URL. The key must be permitted to retrieve subscriptions and portal
configurations and create portal sessions. Enable cancellation in that Stripe
configuration with `mode=at_period_end` and `proration_behavior=none`.

An authorized payer owner can call
`POST /v1/billing-accounts/{accountId}/subscriptions/{subscriptionReference}/cancellation-session`.
The API retrieves the test-mode subscription, verifies that it belongs to the
payer's journaled customer, and checks that the specified portal configuration
is active, test-mode, and follows the policy above before issuing a restricted
Stripe `subscription_cancel` deep link. It returns 404 for an inaccessible payer
or subscription, 409 for a missing customer or a terminal subscription, and
503 for an unavailable or incompatible portal configuration. Each call creates
a new short-lived session; its URL is a sensitive bearer link. Issuing the link
does not cancel the subscription. Stripe performs the cancellation only if the
user completes the hosted flow, and webhook processing may be delayed or fail.

**This cancels the entire Stripe subscription**, including every organization
and module billed through it; it does not remove a single module or seat.
Provider configuration can change after the API checks it, so the policy check
is not an atomic guarantee for a later portal action. Entitlement changes,
auditing, customer communications, and production-safe cancellation policy
enforcement are not implemented. Do not use this flow for real customers.

An opt-in sandbox integration test verifies that the Stripe gateway rejects a
different customer, creates a cancellation deep link, and leaves the synthetic
subscription active and unscheduled for cancellation when the link is not
opened. It does not exercise Billing authorization, a hosted customer action,
webhook delivery, or entitlement changes. The test creates a dedicated portal
configuration and attempts to deactivate it and delete its synthetic customer
even on failure. Stripe retains the inactive configuration and may retain test
invoices or other artifacts. A customer or configuration creation or cleanup
failure includes a random probe marker for locating the test resources; do not
remove unrelated resources. Provider failures report a fixed, non-sensitive
category rather than the provider response. Sandbox tests in this test process
run serially; other processes can still use the sandbox concurrently.

To run it in a dedicated sandbox, set `BILLING_STRIPE_SANDBOX_TESTS=true`,
`BILLING_STRIPE_SANDBOX_KEY` to a full test secret key, and
`BILLING_STRIPE_SANDBOX_PRICE_ONE` to a compatible recurring licensed test
price through a trusted process-level method. Never put the key in shell
history, source, logs, screenshots, or chat. Verify that the test passes
rather than skips, and unset the variables afterward:

```powershell
dotnet test .\tests\Billing.IntegrationTests\Billing.IntegrationTests.csproj --filter "FullyQualifiedName~StripeCancellationPortalSandboxTests"
```

For read-only test-mode subscription queries, enable payer routes, configure a
Stripe test key, and set `Billing:Subscriptions:Enabled=true`. An authorized
payer owner can call `GET /v1/billing-accounts/{accountId}/subscriptions`.
The endpoint returns 409 until a completed customer exists, and reads up to 25
subscriptions of any status directly from Stripe. If `nextCursor` is not null,
pass it as the `startingAfter` query parameter to request another page.
Pagination is not a point-in-time snapshot: subscriptions can change between
requests. Stripe may return only part of a subscription's item list; in that
case `itemsHaveMore` is true. Use
`GET /v1/billing-accounts/{accountId}/subscriptions/{subscriptionReference}/items`
and follow its `nextCursor` through `startingAfter` to read all item pages.
The service checks that each returned subscription explicitly reports test mode,
and checks that the subscription belongs to the payer's Stripe customer
before reading its items. Item billing-period timestamps are included when
Stripe provides them. The subscription and item-page responses include
`hasPendingUpdate`: true means Stripe reported a pending update, false means it
explicitly reported none, and null means the field was not supplied. When an
update is pending, `pendingUpdateExpiresAt` is its provider-reported expiration.
These are point-in-time observations, not proof of payment or application. The
quantities are Stripe price totals, not organization seat allocations.
This view does not prove that invoices are paid or grant entitlements.

For read-only test-mode invoice history, enable payer routes, configure a Stripe
test key, and set `Billing:Invoices:Enabled=true`. An authorized payer owner can
call `GET /v1/billing-accounts/{accountId}/invoices` and follow `nextCursor` via
the `startingAfter` parameter, as with subscriptions. Each page contains up to
25 invoices directly from Stripe. Each returned invoice must explicitly report
test mode. Amounts are integer values in the smallest
currency unit; the currency determines how to display them. When Stripe supplies
subscription parent details, the view includes `subscriptionReference`; a null
value does not prove that the invoice has no subscription. The reference is
provider-reported and is not independently checked against a subscription
snapshot. Hosted invoice
URLs may be absent and, when present, are sensitive bearer links. Treat them
as confidential. Pagination is not a point-in-time snapshot, and this view
does not allocate charges across organizations or grant entitlements.

With the same invoice feature enabled, an authorized payer owner can call
`GET /v1/billing-accounts/{accountId}/invoices/{invoiceReference}/payments`.
The service checks the invoice belongs to the payer's completed Stripe customer
before listing up to 25 test-mode invoice-payment allocations. Follow
`nextCursor` with `startingAfter`; pages are not a point-in-time snapshot.
The response includes the payment type and reference, requested and nullable
paid amounts in the currency's smallest unit, status, and creation time.
An allocation can be partial and can refer to a payment intent, charge, or
payment record. A missing or inaccessible invoice returns 404. These allocations
are not a complete payment ledger and do not establish entitlements.

For read-only test-mode payment intent history, enable payer routes, configure a
Stripe test key with permission to list payment intents, and set
`Billing:PaymentIntents:Enabled=true`. An authorized payer owner can call
`GET /v1/billing-accounts/{accountId}/payment-intents` and follow `nextCursor`
via `startingAfter`. Each page contains at most 25 current Stripe payment
intents for the payer's completed, matching customer; each must explicitly be
test-mode. The response includes status, currency, intended amount, amount
received, and creation time, but no client secret or payment method details.
Amounts use the currency's smallest unit. Pagination is not a point-in-time
snapshot. A payment intent is not proof of invoice settlement, and this view
does not match intents to invoices or include every payment, refund, dispute,
credit, or balance transaction. It is not a payment ledger and does not grant
entitlements.

For read-only test-mode refund snapshots, enable payer routes, configure a Stripe
test key, and set `Billing:Refunds:Enabled=true`. An authorized payer owner can
call `GET /v1/billing-accounts/{accountId}/refunds` and follow `nextCursor` via
`startingAfter`. Each page contains at most 25 snapshots ordered by refund ID,
not creation time, and includes the refund's last reconciliation time. This
endpoint reads Billing's database, not Stripe, and may be stale or incomplete
even when it returns an empty page. The webhook worker below must be enabled and
successfully process supported events to populate and update snapshots; enabling
refund queries alone does not start it. Pagination is not a point-in-time
snapshot. The result is not a complete refund ledger, does not initiate a
refund, and does not grant or revoke entitlements.

For read-only test-mode dispute snapshots, enable payer routes, configure a
Stripe test key, and set `Billing:Disputes:Enabled=true`. An authorized payer
owner can call `GET /v1/billing-accounts/{accountId}/disputes` and follow
`nextCursor` via `startingAfter`. Each page contains at most 25 snapshots
ordered by dispute ID, not creation time. The response includes the disputed
charge, optional payment intent, status, amount, creation and last refresh
times, and the optional provider evidence deadline as Unix seconds. A null
deadline means none was supplied; zero means the bank or card company does not
allow a response, and positive values are deadlines.
These are database snapshots, not a live Stripe query. They can be stale or
incomplete, including on an empty page, and pagination is not a point-in-time
snapshot. The worker must successfully process supported dispute events to
populate them. Use Stripe directly for current deadlines and evidence submission;
this endpoint does not submit evidence or grant or revoke entitlements.

For test-mode webhook ingestion, also set `Billing:Webhooks:Enabled=true`,
`Billing:Stripe:LiveMode=false`, and `Billing:Stripe:WebhookSecret` to a test
endpoint signing secret. Stripe can then send JSON to
`POST /v1/webhooks/stripe` through an HTTPS development tunnel. The endpoint
verifies signatures against the original body, limits bodies to 1 MiB, and
stores verified events before responding. An HTTP 200 confirms **inbox storage
only**; it does not mean an event was processed. Configure the Stripe endpoint
for the API version expected by the installed Stripe SDK
(`StripeConfiguration.ApiVersion`). There is no production webhook endpoint or
automatic inbox retention.

To enable the optional reconciliation worker, also enable payer endpoints,
set `Billing:WebhookProcessing:Enabled=true`, and configure a Stripe test key
with permission to retrieve Checkout sessions, refunds, disputes, and charges. The worker handles
`refund.created`, `refund.updated`, `refund.failed`, and `charge.refund.updated`.
It also handles `charge.dispute.created`, `charge.dispute.updated`,
`charge.dispute.closed`, `charge.dispute.funds_withdrawn`, and
`charge.dispute.funds_reinstated`.
It also handles `checkout.session.completed`,
`checkout.session.async_payment_succeeded`, and
`checkout.session.async_payment_failed` for journaled Checkout sessions.
For each supported event, it fetches current Stripe state
instead of trusting the event's potentially stale snapshot, verifies the test
mode and journaled customer association, and atomically stores the association
or snapshot and the processed event state. For refunds, the worker
retrieves the refund and its charge, verifies the charge is test-mode and its
customer matches the journal, and stores the refund status, amount, currency,
charge, optional payment intent, and creation time. Refunds without a supported
charge, known status, or associated customer fail processing. This is not a
complete refund or payment ledger. Dispute reconciliation validates both the
dispute and its associated charge as test-mode and associates the charge's
customer with the journaled payer. It stores the dispute's status, amount,
currency, charge, optional payment intent, creation time, and evidence deadline;
it does not store evidence or customer details. The deadline is represented in
Unix seconds: null means no deadline was supplied, zero means the bank does not
allow a response, and a positive value is the deadline. The snapshot can be
stale or incomplete, and is not a complete
dispute or payment ledger. Credits are not reconciled.
For Checkout completion the worker checks the journaled customer and current
test-mode session, then stores an association among the session, subscription,
and the original validated proposal, plus the provider's current session
`payment_status`. Events received before the session is journaled are retried.
If the current session has no subscription reference, reconciliation fails for
investigation rather than inventing an association. Event names do not determine
the stored status: out-of-order events also trigger a current-state fetch. The
association may be recorded while payment is unpaid; it is not proof of payment,
current subscription quantities, seat allocation, or an entitlement. It does
not import sessions created outside this service.
An authorized caller can read an association at
`GET /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}`.
The caller must currently own the payer and every organization in the stored
proposal, and each must remain linked. The result contains the session,
subscription, original proposed seats, `refreshedAt`, and `paymentStatus`.
The status is `paid`, `unpaid`, or `no_payment_required`. It is an observation at `refreshedAt`, can be
stale, and does not establish ongoing payment, settlement, or entitlements.
A 404 may mean the
worker has not processed the event; it does not prove that no subscription
exists. Enabling Checkout does not enable the worker.

For isolated Development testing only, set `Billing:SeatAssignments:Enabled=true`
in addition to the payer and Checkout settings. For a recorded completion, use
`GET /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/assignments?organizationId=<guid>&moduleCode=<code>`
to list up to 20 assigned user IDs, with a nullable `nextCursor`; supply it as
`after=<guid>` for the next page. Use `PUT` or `DELETE` on the same path with
`/{userId}` appended before the query string to assign or remove a user. PUT
and DELETE are idempotent. The caller must currently own the payer and every
organization in the original proposal, and those organizations must remain
linked. PUT also asks Identity for an active tenant membership and requires the
caller to have Identity's tenant user-read and membership-read permissions. The
request rechecks proposal authority and the same active membership before the
write; an Identity outage returns 503, not an assignment. The record includes
the observed Identity membership ID; a later explicit PUT can
rebind the same user to a new membership. An unavailable or
unauthorized proposal or member returns 404; the original proposal's seat limit
returns 409 when full. Removing an assignment does not require the user to
remain active. Responses are not cached.

An authorized owner can explicitly reconcile up to 20 assignments at a time
with `POST /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/assignments/reconcile?organizationId=<guid>&moduleCode=<code>`.
The caller also needs Identity's `Tenant.MembershipRead` permission for the
target organization; Billing does not store the caller's token for later use.
The response contains `removed` and a nullable `nextCursor`; supply that cursor
as `after=<guid>` to continue. Billing asks Identity for the existing membership
IDs and removes an assignment only when its original membership is absent or
has been replaced. Identity denial, malformed results, or an outage never count
as an empty membership set. Billing rechecks authority before deletion, and SQL
row versions prevent deleting an assignment that changed or was recreated after
the scan. Repeat from the beginning to pick up concurrent additions. This is an
explicit, point-in-time cleanup, not automatic synchronization: it retains
inactive memberships and does not check disabled user status.

These records are **only assignments against the original Checkout proposal**.
They can be recorded when Checkout is unpaid. They do not prove current Stripe
quantities, subscription status, payment, continuing Identity membership, or
access, and must not be used to grant access. Identity checks and Billing writes
are not atomic; pagination is not a snapshot. Later subscription changes and
automatic revocation are not synchronized. Authoritative capacity, access
decisions, and revocation remain unimplemented; do not enable this feature in
production.

The membership-binding migration refuses to run if proposal assignments already
exist, because it cannot safely infer their Identity membership IDs. Review and
explicitly resolve those development records before retrying; the migration does
not delete or silently convert them.

An authorized caller can also request
`GET /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/quantity-comparison`.
The API aggregates the original journaled quantities by Stripe price and
compares them to current subscription items after checking the subscription's
customer. It returns `matchesOriginal` as true or false only when the first
item page is complete and every item has a quantity. Otherwise it returns null
with `incompleteReason` set to `more-items` or `quantity-unavailable`. The
Stripe key needs permission to retrieve subscriptions and list their items.
This compares provider price totals, not individual organization allocations;
quantities can change immediately after the read. A match does not establish
payment, current seat ownership, active subscription status, or entitlements.

For a non-mutating test-mode invoice estimate of a proposed change, also set
`Billing:ChangePreviews:Enabled=true` and call
`POST /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/change-preview`
with the same complete `items` shape as Checkout. The caller must currently own
the payer and every original and proposed linked organization. The service
resolves prices from its configured catalog, requires the current subscription
items to match the original Checkout price totals and Stripe to explicitly report
no pending update, validates the requested
prices, and previews at most 20 item changes with Stripe's
`always_invoice` behavior, matching the planned submission's proration policy.
Incomplete pages, duplicate current prices,
quantity drift, a pending or unknown pending-update state, and requests with no
provider item changes return 409. This is
not a way to reallocate seats between organizations without changing provider
totals. The Stripe key must be permitted to retrieve prices and subscriptions,
list subscription items, and create invoice previews. After authorization, the
subscription read, price validation, and invoice preview share a 20-second
provider timeout; an upstream timeout returns 503.

The returned `amountDue` and `total` are the provider's estimated **next
invoice**, which can include other pending charges, credits, discounts, and
taxes; `total` may be negative. It is not necessarily the immediate charge or
the recurring price. Provider state can change between the item read, preview,
and a later action, so this is not a quote or a guarantee. The preview does not
change the subscription, reserve a price, collect payment, update allocations,
or grant access. No subscription-change mutation exists yet. Stripe's
[customer portal](https://docs.stripe.com/customer-management#limitations)
cannot update subscriptions with multiple products, and its
[update-confirm flow](https://docs.stripe.com/customer-management/portal-deep-links)
supports only single-item subscriptions; neither is a substitute for the
multi-module change workflow.
The database contains a fenced subscription-change journal for future mutation
work. It currently allows only one unresolved operation per recorded
subscription, uses five-minute leases and stops uncertain automatic retries
after 23 hours. A recorded provider response is only `submitted`, not proof of
application or payment. There is deliberately no public mutation, automatic
resolution, release, or recovery mechanism yet; do not write entries manually
or use the journal to submit provider changes. Journal request data is sensitive
operational data and needs restricted access and a reviewed retention policy.
With Development Checkout enabled, `Billing:ChangeQueries:Enabled=true` also
enables the read-only
`GET /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/changes/{operationId}`.
It requires recent MFA and current payer ownership, checks the recorded Checkout
customer and subscription association, and requires the caller to own every
original and proposed linked organization. A missing or inaccessible operation
returns 404. The uncached response contains the proposed purchases, creation
and optional submission times, and the pending-update state observed in the
submission response, if reported. `observedPendingMarkerMatches` is true if
that response's pending-update metadata contained the expected operation marker;
false means an explicitly reported metadata object did not contain that marker
or contained a different value. Null means the observation was unavailable or
not applicable, including missing metadata and responses without
a pending update. This response-time observation can be stale and is not proof
of payment, application, or causation. After all organization checks, the query
also returns `observedInvoiceCreationEvents`: zero, one, or two, where two means
at least two matching `invoice.created` events in the signed inbox. The match
checks the exact change request key and the event's customer and subscription.
It does not expose the request key or invoice identifier as separate fields. Zero does not mean no
invoice exists: event delivery can be missing or delayed, and the destination
must be configured to send `invoice.created`. A positive count is not proof of
payment, application, or entitlement and never releases the journal fence. If
exactly one event matches, the query retrieves that invoice from Stripe, checks
its customer and subscription, and returns `invoice.status` and, for an open
invoice only, `invoice.hostedUrl` when Stripe supplies one. Multiple matching
events or no delivered event produce a null invoice observation rather than
choosing an invoice. The query checks payer and organization authority and
event uniqueness again after the Stripe request. These checks are not atomic;
Stripe or Identity state can change immediately afterward. An open invoice or
hosted page does not prove a pending update will apply. Treat the URL as sensitive,
do not log or cache it, and let Stripe handle any payment. Invoice retrieval uses
a 20-second deadline and requires the Stripe key to allow invoice reads. The
response does not contain a separate Stripe price, customer, item, or invoice ID;
the hosted URL itself is sensitive. Neither a recorded response nor a missing
response establishes whether the change applied or was paid. No endpoint
currently creates these change records; the query does not submit or resolve an
operation or release its fence.
The same gate also enables
`GET /v1/billing-accounts/{accountId}/checkout/completions/{sessionReference}/changes/{operationId}/quantity-comparison`.
After the same authorization checks, this reads the current test-mode Stripe
subscription and a bounded first page of its items. `matchesBaseline` and
`matchesProposed` compare aggregate price quantities with the saved pre-change
and proposed totals. Either is null with `incompleteReason` set to `more-items`
or `quantity-unavailable` if the page cannot be compared. The response includes
the provider-reported pending-update state, when available, and `comparedAt`;
the pending-update and item reads are separate and may not represent one atomic
instant. The Stripe key must permit subscription retrieval and item listing.
Provider calls are limited to 20 seconds. A match does **not** prove this
operation caused the state, that an update applied, that an invoice was paid,
or that any organization has an entitlement. The comparison never resolves or
releases the journal operation.
When a response is recorded, the journal can retain the pending-update state
and latest-invoice field observed in that response, including whether either
field was omitted. The latest invoice may predate the change; the observation
does not prove an invoice was generated, paid, or related to the operation, and
can become stale. Older submitted journal entries have unknown marker observations.
An internal payer-scoped journal read retains the original request and observation
for future recovery; the raw request data is not exposed by the status endpoint.
An internal, unregistered test-mode Stripe submission primitive exists for future
integration. It uses stable idempotency and canonical provider parameters with
`pending_if_incomplete` and `always_invoice`, but it does not authorize users,
journal requests, resolve uncertain outcomes, or guarantee an invoice, payment,
or applied change. New version-two provider requests include a deterministic,
non-secret `billing_change_operation` subscription metadata marker bound to the
payer and operation IDs. Stripe supports metadata on pending updates from API
version `2026-05-27.dahlia`; the installed SDK currently sends
`2026-12-16.endive`. Revalidate this behavior and webhook versions before any
SDK upgrade or deployment. Metadata is mutable and can be stale, absent, or
overwritten: it is only a correlation aid, not proof of payment, application,
or causation. See [Stripe's pending-update metadata change](https://docs.stripe.com/changelog/dahlia/2026-05-27/pending-subscription-update-metadata).
The strict parser restores version-two provider requests exactly for retries.
A separate internal version-one journal request binds that provider request to the
recorded Checkout session, prior item identifiers, prices and quantities, and the
server-resolved desired organization allocations. It verifies that the provider
modifications match the saved basis and desired totals, and checks the payer,
operation and subscription against the journal row during restoration. It does
not itself authorize the caller, verify the Checkout association, or guarantee the
provider basis remains current. Requests exceeding 16,000 UTF-16 characters are
rejected. An unregistered internal coordinator checks the recorded Checkout
customer and subscription, claims the complete request in the journal before
calling the provider, and records the response only under the acquired lease. A
provider exception, cancellation, or lost lease leaves the operation unresolved;
an identical retry must restore its exact saved request and remains subject to
the journal's lease and retry window. The coordinator does not authorize users,
check that the provider basis is current, reconcile payment or application, or
release the fence. It must not be exposed until those protections are implemented.
A separate unregistered orchestration layer shares the preview's authorization
and provider preflight for an initial submission, capturing each resolved price
in the saved allocation. It reauthorizes the original and saved proposed
organizations before an exact-request retry; a changed proposal conflicts.
These checks do not reserve Identity authority or Stripe state. They still use
the original Checkout as their basis and cannot support a subsequent change
after provider quantities diverge. The layer has no public route, reconciliation,
recovery, entitlement decision, or safe fence release.
The preview remains an estimate, not an exact quote for this submission: the
preview does not reserve the proration time, provider state, prices, or payment.
No endpoint invokes the submission layer.
Stripe notes that a pending update can be applied without successful payment when
a paused subscription resumes to active or past due. Therefore even a verified
pending-update-applied event is not, by itself, proof of payment. See
[Stripe pending updates](https://docs.stripe.com/billing/subscriptions/pending-updates).
No snapshot allocates seats or grants entitlements.
Subscription, invoice, payment-intent, and other unsupported events remain in
the inbox unprocessed. The initial migration does not create subscription,
invoice, or payment-intent snapshot tables; their query endpoints read Stripe.
The undeployed migration history was replaced with a clean initial baseline. Use a
fresh development database with it; it does not upgrade databases created with the
earlier migration history. Do not delete an existing database without first
confirming its contents and obtaining the appropriate authorization.

Workers serialize each projection through a separate transaction-owned SQL
application lock, including while waiting for Stripe. The worker handles the
three projections sequentially; a slow provider call can delay the others.
Transient database errors reported by the provider are logged without exception
details and retried after five seconds with a fresh scope; other unexpected
database or application errors stop the host and require investigation. The
in-flight inbox transaction is rolled back, leaving the event unprocessed rather
than marking an unexpected Checkout provider error as permanently invalid.
Host-level exception logging can contain sensitive diagnostic data and must be
controlled before deployment. This is not a
production monitoring or recovery strategy.
Provider calls are limited to 20
seconds; failed attempts are retried after 30, 60, 120, and 240 seconds, then
marked `failed` after the fifth failure. Invalid event or provider data and
conflicting payer associations fail immediately. A failure is logged without
payloads or credentials; `LastFailureCategory` on the inbox row records a
non-sensitive diagnostic category. Non-transient database failures stop the host
instead of silently acknowledging processing. A disposable SQL Server
integration test verifies all three projections using a database user with `SELECT`
on billing accounts and external operations, `SELECT` and `UPDATE` on the inbox,
and `SELECT`, `INSERT`, and `UPDATE` on the three projection tables. It also verifies
the application locks under that user. This does not cover the separate inbox
receiver or other API operations, Azure SQL identities, migrations, or a full
runtime permission review. Clock coordination, alerts, independent operational
auditing, throughput, and an automated recovery tool remain release requirements.
Snapshots reference their last event, so do not delete inbox rows
without an approved retention design.

The Development worker emits the .NET meter `Billing.WebhookReconciliation`
and counter `billing.webhook.reconciliation.attempts`. Its only dimensions are
`projection` (`refund`, `dispute`, or `checkout`) and `outcome` (`processed`,
`retry`, or `failed`). It counts committed attempts, not idle or lock-contended
polls, and contains no event, payer, or customer identifiers. A retry or failure
is not a successful reconciliation. Counters are process-local and reset on
restart; a process or collector failure can lose measurements. They are not a
durable audit record and do not report the current backlog. The same meter also
emits the tag-free counters `billing.webhook.reconciliation.cycles` after all
three projections are polled and `billing.webhook.reconciliation.database_failures`
when a transient SQL failure causes a retry. A collector can alert on missing
cycle increments while the worker is expected to run, or on database failures;
cycles can occur while queues are empty or locks are busy and do not prove that
events are being reconciled. No exporter, monitoring service, or alerts are
configured here. A separately approved collector and alerting setup may incur
costs and is still required before relying on these signals operationally.

For **development test data only**, an authorized database operator can inspect
the current inbox backlog without selecting event identifiers or payloads. The
`unhandled` row contains event types that the current worker intentionally does
not process; its pending count is not a worker queue. `delayed` is a subset of
pending records scheduled for a future retry. This point-in-time query is not an
alert, does not prove webhook delivery, and requires restricted database access.

```sql
WITH [classifications] AS (
	SELECT CASE
		WHEN [EventType] COLLATE Latin1_General_100_BIN2 IN
			('refund.created', 'refund.updated', 'refund.failed', 'charge.refund.updated') THEN 'refund'
		WHEN [EventType] COLLATE Latin1_General_100_BIN2 IN
			('charge.dispute.created', 'charge.dispute.updated', 'charge.dispute.closed',
			 'charge.dispute.funds_withdrawn', 'charge.dispute.funds_reinstated') THEN 'dispute'
		WHEN [EventType] COLLATE Latin1_General_100_BIN2 IN
			('checkout.session.completed', 'checkout.session.async_payment_succeeded',
			 'checkout.session.async_payment_failed') THEN 'checkout'
		ELSE 'unhandled'
	END AS [Projection], [ProcessingState], [NextAttemptAt], [ReceivedAt]
	FROM [StripeWebhookEvents]
	WHERE [ProcessingState] IS NULL OR [ProcessingState] = 'failed'
), [projections] AS (
	SELECT [Projection] FROM (VALUES ('refund'), ('dispute'), ('checkout'), ('unhandled')) AS [names]([Projection])
)
SELECT [p].[Projection],
	COUNT_BIG(CASE WHEN [c].[Projection] IS NOT NULL AND [c].[ProcessingState] IS NULL THEN 1 END) AS [Pending],
	COUNT_BIG(CASE WHEN [c].[Projection] IS NOT NULL AND [c].[ProcessingState] IS NULL AND [c].[NextAttemptAt] > SYSUTCDATETIME() THEN 1 END) AS [Delayed],
	COUNT_BIG(CASE WHEN [c].[ProcessingState] = 'failed' THEN 1 END) AS [Failed],
	MIN(CASE WHEN [c].[ProcessingState] IS NULL THEN [c].[ReceivedAt] END) AS [OldestPendingAt]
FROM [projections] AS [p]
LEFT JOIN [classifications] AS [c] ON [c].[Projection] = [p].[Projection]
GROUP BY [p].[Projection]
ORDER BY [p].[Projection];
```

For **development test data only**, an authorized database operator can inspect
failed records without selecting their sensitive payloads:

```sql
SELECT [Reference], [EventType], [AttemptCount], [LastFailureCategory]
FROM [StripeWebhookEvents]
WHERE [ProcessingState] = 'failed';
```

After investigating and correcting the cause, a database operator may retry a
specific verified event using the same lock as its projection. Replace the
placeholders with the exact event ID, `refund`, `dispute`, or `checkout`, and a
short, non-sensitive reason. The operator needs access to update the inbox and
insert audit records. The transaction records the event ID, type, prior failure,
reason, database identities, and time without copying the payload. This local
record is not tamper-proof: privileged operators can bypass or change it. Secure
database access, independent SQL auditing, retention, and a production recovery
process are still required. Requeuing does not prove successful reconciliation.

```sql
DECLARE @eventId nvarchar(255) = N'evt_REPLACE_WITH_TEST_EVENT_ID';
DECLARE @projection varchar(16) = 'refund';
DECLARE @reason nvarchar(max) = N'REPLACE_WITH_NON_SENSITIVE_REASON';
DECLARE @lockResult int;
IF @projection NOT IN ('refund', 'dispute', 'checkout')
	THROW 50000, 'Invalid reconciliation projection.', 1;
IF @reason IS NULL OR LEN(LTRIM(RTRIM(@reason))) = 0 OR DATALENGTH(@reason) > 512
	OR @reason = N'REPLACE_WITH_NON_SENSITIVE_REASON'
	THROW 50003, 'A nonempty recovery reason of at most 256 characters is required.', 1;
DECLARE @resource nvarchar(255) = CASE @projection
	WHEN 'refund' THEN N'Billing.RefundReconciliation'
	WHEN 'dispute' THEN N'Billing.DisputeReconciliation'
	ELSE N'Billing.CheckoutCompletionReconciliation' END;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
EXEC @lockResult = sys.sp_getapplock
	@Resource = @resource, @LockMode = N'Exclusive',
	@LockOwner = N'Transaction', @LockTimeout = 5000, @DbPrincipal = N'public';
IF @lockResult < 0
BEGIN
	ROLLBACK TRANSACTION;
	THROW 50001, 'Could not acquire the reconciliation lock.', 1;
END;
DECLARE @recovered TABLE (
	[EventReference] nvarchar(255), [EventType] nvarchar(255),
	[PreviousAttemptCount] int, [PreviousFailureCategory] varchar(32)
);
UPDATE [StripeWebhookEvents]
SET [ProcessingState] = NULL, [AttemptCount] = 0, [NextAttemptAt] = NULL,
	[LastFailureCategory] = NULL
OUTPUT deleted.[Reference], deleted.[EventType], deleted.[AttemptCount], deleted.[LastFailureCategory]
	INTO @recovered
WHERE [Reference] = @eventId AND [ProcessingState] = 'failed' AND
	((@projection = 'refund' AND [EventType] COLLATE Latin1_General_100_BIN2 IN
		('refund.created', 'refund.updated', 'refund.failed', 'charge.refund.updated'))
	OR (@projection = 'dispute' AND [EventType] COLLATE Latin1_General_100_BIN2 IN
		('charge.dispute.created', 'charge.dispute.updated', 'charge.dispute.closed',
		'charge.dispute.funds_withdrawn', 'charge.dispute.funds_reinstated'))
	OR (@projection = 'checkout' AND [EventType] COLLATE Latin1_General_100_BIN2 IN
		('checkout.session.completed', 'checkout.session.async_payment_succeeded', 'checkout.session.async_payment_failed')));
IF @@ROWCOUNT <> 1
BEGIN
	ROLLBACK TRANSACTION;
	THROW 50002, 'No matching failed event was found for this projection.', 1;
END;
INSERT INTO [StripeWebhookRecoveryAudits]
	([EventReference], [EventType], [Projection], [PreviousAttemptCount], [PreviousFailureCategory],
	 [Reason], [OriginalLogin], [DatabasePrincipal], [RecoveredAt])
SELECT [EventReference], [EventType], @projection, [PreviousAttemptCount], [PreviousFailureCategory],
	@reason, ORIGINAL_LOGIN(), USER_NAME(), SYSUTCDATETIME()
FROM @recovered;
COMMIT TRANSACTION;
```

Use .NET user secrets or environment variables for local connection strings
and signing secrets; never commit them. Configure a trusted TLS edge and
appropriate CORS before connecting a separate browser application. No CORS
policy is enabled by default.

## Azure foundation

`infra/terraform` defines a foundation for a separate Billing SQL database and
an internal Container App. It has been used for a partial development
deployment; clean provisioning and end-to-end integration remain unverified.
It expects an existing, appropriately
secured SQL server, Container Apps environment, and Key Vault. The server may be
shared with Identity, but the Billing database must be separate. Review the
server's Entra-only authentication, private networking, backups, registry access,
and the environment's logging before using it. Each clone must use resources
its operator owns or is explicitly authorized to use; never copy another
developer's subscription, state backend, secrets, or environment identifiers.

Like Identity's development configuration, the API pulls a digest-pinned GHCR
image using a registry username and a versioned Key Vault password reference.
Its dedicated managed identity receives `Key Vault Secrets User` scoped to that
secret. Terraform never reads the password value; provision and rotate the
credential separately, with least-privilege package access. Confirm the Key Vault
uses Azure RBAC and is reachable from the Container Apps environment. It runs in
Production with account, webhook, and worker features disabled by default;
`/health` is liveness only. An explicit development configuration can opt in
to test-only functionality as described below, but public routing, alerts and
end-to-end deployment remain unverified. This is not a production release.

For an initial database and managed-identity-only stage, set `deploy_api = false`
and omit `app_image` and `development_registry`; leave `migration_job` unset.
The API and its registry role assignment will not be created. Changing this
setting on an existing deployment proposes removal of those resources, so
review the entire plan and ownership before applying. To enable the API or
migration job later, provide their reviewed image and registry inputs and
review a new plan; this stage does not establish database permissions or
secret connectivity.

### Optional development API

The optional `development_api` object requires `deploy_api = true` and an
existing registry configuration. It enables development payer routes, which
still require authorized owners and recent Auth0 MFA evidence. Deferring MFA
does not bypass these checks. Use only test accounts and Stripe test-mode data.

```hcl
development_api = {
  identity_authority      = "https://<auth0-domain>/"
  identity_audience       = "<identity-api-audience>"
  identity_origin         = "https://<verified-identity-api-origin>/"
  mfa_claim_namespace     = "https://<mfa-claim-namespace>/"
  allowed_clients         = ["<approved-human-client-id>"]
  trusted_proxy_addresses = ["<verified-immediate-proxy-ipv4>"]
  stripe_key = {
    name    = "<test-key-secret-name>"
    version = "<32-character-secret-version>"
  }
  checkout = {
    success_url = "https://<verified-ui-origin>/success"
    cancel_url  = "https://<verified-ui-origin>/cancel"
    prices      = { reports = "<sandbox-price-id>" }
  }
  webhook = {
    secret_name    = "<webhook-signing-secret-name>"
    secret_version = "<32-character-secret-version>"
    processing     = false
  }
}
```

Omit `checkout`, `webhook`, and `stripe_key` when they are not needed.
Checkout and webhook processing require a test key; webhook ingestion requires
a distinct signing secret. Provision all secret values separately in the
existing Key Vault, not in Terraform inputs. Terraform grants the API identity
access at each secret-name scope; the container references pinned versions.
It configures managed-identity SQL authentication, but the separate database
principal and least-privilege permissions must still be provisioned and verified.

For payer-only operation, with Checkout and webhooks disabled, a database
administrator can run `infra/sql/payer-runtime.sql` against the migrated Billing
database, then assign only `BillingPayerRuntime` to the verified Billing API
managed-identity database user. The script refuses to alter an existing role.
Verify the identity's SQL SID against its managed-identity client ID and inspect
effective permissions and other memberships before assigning it. The role has
only `SELECT` and `INSERT` on the two payer-association tables; it does not
provide Checkout, webhook, or other optional feature permissions. Provision and
test separate least-privilege grants before enabling those features.

Ingress remains internal. Proxy addresses must identify the exact immediate
IPv4 proxies and are trusted for one `X-Forwarded-Proto` hop only. Verify the
actual ingress path strips client-supplied forwarding headers and that only the
reviewed edge can reach the app; do not enable this configuration when that
boundary is unknown. A webhook also requires a separately reviewed public HTTPS
route and Stripe destination. `api_ingress_fqdn` is null until the app exists,
and does not prove DNS, TLS or connectivity. Enabling webhook processing sets
one minimum replica and can incur ongoing charges.

Use the following shape for an ignored, access-controlled Terraform variable
file. Replace every placeholder with resources and images you are authorized to
use. Choose a separate Billing database and an explicit SKU after reviewing
regional availability and costs. Use your own GitHub user or organization for
`ghcr_owner`; for the migration workflow this must be the owner of the GitHub
repository running that workflow. Publish images to that owner's GHCR packages.
The password itself must not be a variable or committed to a file:

```hcl
subscription_id              = "<your-subscription-id>"
resource_group_name          = "<your-existing-resource-group>"
location                     = "<your-azure-region>"
container_app_environment_id = "<your-existing-container-apps-environment-resource-id>"
sql_server_id                = "<your-existing-sql-server-resource-id>"
database_name                = "<your-separate-billing-database-name>"
database_sku                 = "<your-reviewed-sql-database-sku>"
database_free_tier           = false # Set true only for a new eligible free-tier database.
database_billable_serverless = false # Set true only after reviewing billable serverless costs.
api_name                     = "<your-billing-container-app-name>"
identity_name                = "<your-billing-api-managed-identity-name>"
ghcr_owner                   = "<your-lowercase-github-owner>"
app_image                    = "ghcr.io/<your-lowercase-github-owner>/billing-api@sha256:<verified-64-character-digest>"
api_cpu                      = <reviewed-consumption-vcpu-count>
api_workload_profile_name    = "<existing-consumption-workload-profile-name>"

development_registry = {
  username                = "<github-package-reader>"
  key_vault_id            = "<existing-key-vault-resource-id>"
  password_secret_name    = "<registry-secret-name>"
  password_secret_version = "<32-character-secret-version>"
}
```

For a new eligible development database, `database_free_tier = true` with
`database_sku = "GP_S_Gen5_2"` requests Azure SQL's serverless free tier. It
uses local backup redundancy, a 32 GiB maximum and a 60-minute inactivity
auto-pause, and pauses when the monthly free compute allowance is exhausted.
Verify subscription and region eligibility, availability, free limits and
other charges before applying; do not assume the whole environment is free.
The database can be unavailable after exhausting its allowance.

The free-tier option creates a new database with AzAPI; it cannot convert an
existing database. The default continues to manage the database with AzureRM,
with a Terraform `moved` block preserving its state address. Do not switch an
existing managed database to this option: its destruction is protected and
requires separate review. Review the saved plan and state ownership before any
replacement, and never remove the protection to force a plan through.

If the free tier is unavailable, an operator can explicitly choose
`database_billable_serverless = true` with `database_sku = "GP_S_Gen5_2"`
instead. This uses a 15-minute inactivity auto-pause, 0.5-vCore minimum,
32 GiB maximum and local backup redundancy; it is **billable**, including
storage and applicable backup charges, and is not a spending cap. The free and
billable options cannot both be enabled. Neither option silently falls back to
the other.

The optional `api_cpu` defaults to 0.25 vCPU and selects the corresponding
Consumption-plan memory at 2 GiB per vCPU. Select a supported size after
reviewing cost and the existing environment's limits; Consumption-only
environments permit at most 2 vCPUs. Keep deployment-specific values outside
source control. `api_workload_profile_name` is optional and defaults to unset;
when the environment uses named workload profiles, set it to the existing
Consumption profile name to avoid drift from Azure's selected profile. Verify
the profile and its costs before selecting it.

The app and its identities use the existing `resource_group_name` by default.
When moving workloads to a different group, `identity_resource_group_name`
can instead select the existing group that holds both Billing identities. This
can preserve their principal IDs and permissions when their existing names and
locations are also retained. Verify the saved plan and current identities
before relying on it. It does not import or move identities, and both
identities use the selected group.
To create a separate, new Billing group, set `create_resource_group = true`
and provide that group's name. The group is protected by `prevent_destroy`;
disabling the option or changing its name after creation requires a separately
reviewed state and resource-lifecycle plan. This does not move the Billing
database: it remains a child of the configured SQL server. Review
cross-resource-group environment access, networking, state, costs, and the
complete plan before enabling the option. Moving or renaming the app and
managed identity can cause Terraform to delete them before creating
replacements. The new identity has a different principal and requires its own
reviewed Azure and database permissions. Plan downtime and rollback; do not
assume the old app remains available.

The manual **Publish development images** workflow can publish the API and
migration images to GitHub Container Registry, but it does not deploy them or
run a migration. Before dispatching it from the current `main` commit, configure
the `development-image-publish` GitHub environment to restrict deployments to
protected branches and require at least one reviewer. Ensure `main` is protected
and prevent administrative bypass where supported. For development, a
configured reviewer may approve their own run; this does not provide independent
review. Enable prevention of self-approval when an independent reviewer is
available.
The workflow requires `PUBLISH` confirmation and successful latest main-branch
CI, migration-image, and Terraform checks for that commit. It rebuilds both
images, tests those exact images, scans for fixable high and critical issues,
then publishes them and reports immutable digests in the job summary. If main
moves during validation, dispatch again. The workflow attests both image
digests; verify the exact digest, repository, workflow, revision and runner
before deployment. Images published before the API attestation was added need
to be republished. Attestations do not replace configuration or workflow review.
A failure during publication may leave one image in the registry; a failed run
is not an approved image pair. Review
package access, retention, and current GitHub Container Registry charges before
use. Required reviewers may be unavailable for private repositories on some
GitHub plans; verify [environment protection availability](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)
before relying on this workflow. No registry or Azure deployment is performed
by local tests.

The backend follows Identity's Azure AD-authenticated remote-state pattern; use
separate state and restricted access for each environment. Never commit backend
configuration, state, variable files, credentials, or customer data. Applying
the configuration can incur Azure SQL, Container Apps, registry, networking, and
monitoring charges, including for shared resources. Review current prices and
obtain explicit approval before provisioning. `prevent_destroy` protects the
database while its resource configuration remains present, but is not a backup.

### Review the development plan and costs

Before provisioning or changing Azure resources, review the actual plan and
estimated recurring and one-time costs with the resource owner and obtain
explicit approval. Do not treat the mocked tests as a plan. Keep plan files,
state, resource identifiers, and environment-specific estimates in an
access-controlled location; do not commit them or post them in public chat.

Review at least:

- The separate Billing database SKU, expected compute and storage, backup
  retention, restore requirements, and regional pricing. Verify any serverless
  pause settings rather than assuming that a database scales to zero.
- The Container App and optional migration job's compute and execution usage,
  plus the shared environment's capacity, logging, networking, and monitoring.
- Key Vault operations, registry storage and transfer, state storage, and any
  effects or charges on shared Identity resources.
- The exact resources and role assignments to be created or changed, existing
  resource dependencies, permissions, and any unexpected replacement or
  destruction. Resolve unexpected changes before approval; database
  `prevent_destroy` is not a substitute for a tested restore.

Use the account's current prices, region, contract, and expected usage for the
estimate. The current foundation is billing-disabled and lacks API database
access; approving it would not sign off a working Billing deployment.

Validate locally without authenticating to Azure or provisioning resources:

```powershell
terraform -chdir=infra\terraform fmt -check -recursive
terraform -chdir=infra\terraform init -backend=false -input=false -lockfile=readonly
terraform -chdir=infra\terraform validate
terraform -chdir=infra\terraform test
```

The Terraform tests use mocked providers and do not verify Azure permissions,
network reachability, image availability, database recovery, or a real deployment.
The separate CI workflow runs the same checks without Azure credentials.

### Optional manual migration job

The optional `migration_job` Terraform input defaults to `null`. When explicitly
configured, it defines a manual Container Apps job, a separate user-assigned
identity, and secret-scoped `Key Vault Secrets User` access for GHCR. It does **not** create a
SQL user, grant database permissions, start a migration, or approve a release.
The job has one replica, no automatic retries, and no command overrides. The
SQL connection uses the migration identity, encryption, and the Billing database;
its public-cloud SQL hostname is derived from `sql_server_id`. Private networking
must resolve and route that hostname correctly. A simple database name without
connection-string delimiters is required when the job is enabled.

Only after reviewing costs and obtaining approval, supply values in an
uncommitted, access-controlled variable file using this shape:

```hcl
migration_job = {
  name                  = "billing-migrate"
  identity_name         = "billing-migration-identity"
  image                 = "ghcr.io/<your-lowercase-github-owner>/billing-migrate@sha256:<verified-64-character-digest>"
  workload_profile_name = "<existing-consumption-workload-profile-name>"
}
```

The optional `workload_profile_name` defaults to unset. For an environment
with named workload profiles, set it to the existing Consumption profile
name so Terraform matches the profile selected by Azure.

Before enabling it, ensure the exact reviewed migration image is available in
GHCR and verify its digest and source revision. Review the plan,
the migration, SQL networking and Entra configuration, then provision the
identity's database user and only the permissions needed by the reviewed
migration. Keep those permissions separate from the API identity and restrict
who can change or start the job.

The optional `migration_starter` input provisions a separate GitHub OIDC
identity, one exact environment federated credential, a custom starter role,
and an assignment scoped to the migration job. It defaults to `null` and
requires `migration_job`. Use independently generated GUIDs and the exact
case-sensitive subject for your repository and its `development-migration`
environment:

```hcl
migration_starter = {
  identity_name      = "id-tdd-billing-ghmig-dev-wus3-001"
  credential_name    = "github-development-migration"
  subject            = "repo:<owner>@<owner-id>/<repository>@<repository-id>:environment:development-migration"
  role_name          = "Billing Development Migration Starter"
  role_definition_id = "<new-role-definition-guid>"
  role_assignment_id = "<new-role-assignment-guid>"
}
```

GitHub may issue a legacy `repo:<owner>/<repository>:environment:development-migration`
subject for older repositories. Verify the actual subject and organization
policy rather than assuming either format; do not log the OIDC token. The
starter is separate from the job's SQL identity and receives no SQL or vault
grant. The job-start action nevertheless permits sensitive template overrides;
only trusted operators may control this identity and environment. The
resources have `prevent_destroy`: removing the input after provisioning
requires an explicitly reviewed lifecycle change, not a routine apply.
Emergency access revocation remains an Azure operation and must be reconciled
with Terraform afterward.

For an existing manually provisioned starter, inventory and back up state,
freeze writers, and import the identity, federated credential, role definition
and exact-job role assignment into their corresponding
addresses using a fresh reviewed plan:

- `azurerm_user_assigned_identity.migration_starter[0]`: identity resource ID.
- `azurerm_federated_identity_credential.migration_starter[0]`: federated
  credential resource ID beneath that identity.
- `azurerm_role_definition.migration_starter[0]`: the Azure provider's
  `<role-definition-resource-id>|<resource-group-scope>` composite import ID.
- `azurerm_role_assignment.migration_starter[0]`: role assignment resource
  ID at the exact migration job.

The Terraform operator needs the reviewed managed-identity, federated
credential, role-definition and role-assignment permissions for this stage.
Never allow a plan to replace an existing starter or its credential without a
separate access and recovery review. An import or successful plan does not
test the GitHub token exchange. After configuring the starter's `AZURE_*`
environment secrets, dispatch `Verify development migration starter` on
current `main`, supplying the exact Azure migration job resource ID. Its
separately approved, read-only probe checks the recorded environment approval,
authenticates as the configured principal and reads that job; it does not
start an execution. The identity still has sensitive start permission, so
protect this workflow and environment as strictly as the migration workflow.

### Approval-gated development migration

The manual `Migrate development database` workflow runs only on current `main`
and uses the `development-migration` GitHub environment. Before enabling it:

1. Configure that environment with at least one individually named required
   reviewer (team-only reviewers are insufficient), prevent administrative
   bypass where supported, and restrict its deployment branches to `main`.
   Self-approval is permitted for development but does not provide independent
   review; prevent it when an independent reviewer becomes available. Verify
   these protections are enforced by the repository's GitHub plan. Restrict
   changes to the workflow, environment, repository variables, and its
   credentials to trusted administrators.
2. Configure environment secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, and
   `AZURE_SUBSCRIPTION_ID` for a dedicated GitHub OIDC identity. Its federated
   credential must be restricted to this repository and environment. Scope its
   Azure access to reading this job and its executions and starting this job;
   it must not be able to modify the job, its identity, or its image. This is
	  distinct from the job's user-assigned SQL migration identity. Start access
   itself is sensitive: Azure permits execution-template overrides and access
   to the job's available identities and secrets even without job write access.
   The workflow sends no overrides, but its OIDC identity must be trusted not to
   bypass it. Do not grant permissions as part of running this workflow.
3. Review the migration and a verified restorable backup. Verify
	  that the exact GHCR digest is present and is the trusted migration image for
	  the current `main` commit. The publication workflow creates a GitHub build
   attestation for the tested migration image. The migration gate verifies it
   against the exact digest, this repository, the publication workflow, current
   main revision and GitHub-hosted runner. Verify this mechanism independently
   for the actual published image before running the migration; a digest or
   image revision label alone is insufficient. Attestation establishes what the
   trusted publication workflow claimed, not an independent review of its code
   or a reproducible build.
4. First exclude other job starters, job configuration writers, and other
   database migration mechanisms, retaining that freeze through execution.
   Review its SQL target, environment, registry, managed identity, and image
   using the captured job snapshot in the next step. Confirm the identity is
   separate from the API identity and has
	  only the reviewed database permissions. The gate permits exactly one
   versioned Key Vault registry secret reference and requires the foundation's
   1,800-second replica timeout. Set environment variables
   `MIGRATION_RESOURCE_GROUP`, `MIGRATION_JOB_NAME`,
   `MIGRATION_IDENTITY_RESOURCE_ID`, `MIGRATION_TRUSTED_IMAGE`, and
   `MIGRATION_TRUSTED_REVISION` to the reviewed values. The revision is the
   full lowercase current main commit SHA; the image must be the full lowercase
	  `ghcr.io/<your-lowercase-github-owner>/billing-migrate@sha256:<digest>` reference.
5. Capture the job in a secure PowerShell 7 operator session without logging
   the configuration:

   ```powershell
	  $json = az containerapp job show --resource-group $ResourceGroup --name $JobName --query '{id:id,location:location,environmentId:properties.environmentId,workloadProfileName:properties.workloadProfileName,identity:identity,configuration:properties.configuration,template:properties.template}' --output json --only-show-errors
   if ($LASTEXITCODE -ne 0) { throw 'Unable to read the job.' }
   $job = $json -join "`n" | ConvertFrom-Json
   ```

   Inspect and review `$job` in that secure session, including its SQL target,
   identity, registry and secrets. Without fetching another snapshot, hash the
   reviewed object and set `MIGRATION_TRUSTED_JOB_SHA256` to the result:

   ```powershell
   $canonical = $job | ConvertTo-Json -Depth 100 -Compress
   [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($canonical))).ToLowerInvariant()
   ```

   Repeat the review whenever the image, revision or configuration changes.
   Restrict repository-level fallback variables as well. Use the same Azure
   CLI output shape as the GitHub runner; serialization or provider changes
   can alter the fingerprint and fail closed. Recompute fingerprints created
   before the query included the workload profile.

Before each run, confirm no other migration is active and keep all other job
starters and configuration writers excluded until this run finishes. GitHub
concurrency only serializes runs in this repository's group; Azure's list and
start operations are not an atomic lock, and other Azure principals can race
them. Azure's execution history is not a distributed lock or a complete audit
log. The workflow cannot enforce this prerequisite or prove the image's origin.
Prevent parallel or external starts and configuration changes with independently
managed access controls and an operator procedure. Also exclude other migration
mechanisms against the same database. If any prerequisite cannot be established,
do not run.

Dispatch the workflow on `main`, provide the exact trusted GHCR digest and enter
`APPLY` only after review and backup confirmation; a configured individual
reviewer must approve the environment and may be the requester. The script
requires that recorded approval for the current run. Re-runs are rejected:
dispatch a new run for a fresh approval because GitHub review history is not
scoped to an attempt. The script rechecks main, the reviewer configuration,
the reviewed full configuration fingerprint and job invariants, rejects active
or unknown execution states, starts without overrides, and waits for the named
execution to succeed. Its checks are point-in-time and do not prevent an
administrator from changing protections or main immediately afterward. A failed
or timed-out workflow does not imply the migration stopped: inspect Azure and
the database before retrying. Verify the resulting schema afterward. Test the
local, credential-free gate checks with `pwsh -NoProfile -File
scripts/test-dev-migration.ps1`.

The Terraform and workflow tests are mocked. GitHub environment protections,
image provenance, managed-identity SQL authentication, the job,
its permissions, networking, registry access, and migration execution have not
been verified in their real environments. The resource can incur Container
Apps, registry, SQL, networking, and monitoring charges when provisioned or run.

## Documentation site

With Python 3.11:

```powershell
python -m venv .venv
.\.venv\Scripts\python -m pip install -r requirements-docs.txt
.\.venv\Scripts\zensical build --clean --strict
.\.venv\Scripts\zensical serve
```

The GitHub Actions workflow builds and publishes this repository's Pages
artifact. Configure the repository's Pages source to GitHub Actions. Its
project Pages path normally follows the repository name, `billing-service`;
this alone does not establish `https://docs.thedevdesk.com/billing/`. A shared
site deployment or appropriate routing and DNS configuration is needed for that
exact path without disrupting Identity. Do not commit generated `site/` files.
