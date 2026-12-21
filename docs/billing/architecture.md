# Architecture and release requirements

## Current status

The existing solution has API, application, domain, and infrastructure
projects, plus unit and integration test projects. The API exposes a process
liveness endpoint and Development-only OpenAPI. Optional payer association,
test-mode Checkout, payment-method portal, subscription, invoice, payment-intent, refund, and dispute queries, and
webhook ingestion routes require SQL and are disabled by default. Liveness does not establish readiness.
An optional Development-only database connectivity probe is separate from
liveness; it does not check schema, Stripe, Identity, webhook processing, or
the ability to complete a billing workflow.

The domain can represent a draft purchase of seats for modules in multiple
organizations. The Stripe adapter can create customers and hosted Checkout and
portal sessions. The Checkout endpoint authorizes the payer and selected
organizations, resolves configured prices, and journals customer and initial
session creation. An authorized proposal query reads the latest journaled
organization/module seat draft, not a current allocation or entitlement. Before
creating a session, it checks that Stripe prices are
active test-mode recurring licensed prices with compatible currency and
interval and no quantity transformation. It allows one current Checkout attempt per payer.
An authorized, paginated catalog query lists configured module codes without
provider prices or a guarantee of current availability.
An optional authorized validation endpoint performs the same price checks without
creating provider resources or a journal entry. A successful check does not
reserve prices, confirm payment or creation permissions, or grant access.
An authorized caller can replace a recorded, expired test-mode session only after
Stripe confirms it has no subscription or enabled recovery path. Uncertain provider
calls still require reconciliation. An authorized read-only endpoint
queries the journaled test-mode session's current Stripe status; it does not
grant access. For recorded completions an informational comparison can detect
changes between original Checkout price totals and a complete current provider
item page, without deriving organization allocations or payment. A separate payment-method portal
endpoint uses the payer's completed, matching customer association and a Stripe
payment-method update deep link. A separately enabled test-mode cancellation
deep link affects an entire owned subscription, not an individual organization
or module. Subscription changes and enforceable seat management are not available.
An independently enabled Development-only assignment experiment records users
against the original Checkout proposal, including unpaid sessions. Its original
capacity limit and point-in-time Identity membership checks do not establish
current paid capacity, continuing membership, or entitlement. No access decision
may rely on these records. Assignments record the observed membership ID so a
future access workflow can distinguish a new membership from a removed one; the
stored ID is not itself a revocation mechanism. An owner may explicitly remove
orphaned proposal assignments in bounded pages; Identity and SQL are not a
single transaction, and inactive or disabled users are not automatically
synchronized.
An opt-in test-mode invoice preview can estimate a proposed multi-item change
when current price totals still match the recorded Checkout and Stripe explicitly
reports no pending update; it does not apply
the change or reserve the estimate. Stripe's hosted update flow does not support
multi-product subscriptions, so it cannot implement the required module changes.
The schema includes a fenced change-submission journal, but it has no mutation
or reconciliation workflow and must not be used to submit changes. An
unregistered coordinator can fence an exact provider request and record a
response without resolving it. It does not authorize users or validate current
provider state. A separate unregistered orchestration layer performs current payer
and organization checks and point-in-time provider preflight for an initial
submission, and reauthorizes the saved allocation before an exact-request retry.
It does not reserve authority or provider state, reconcile outcomes, or release
the fence. The original Checkout comparison is not a current allocation after a
successful change. An unregistered submission primitive binds an operation marker
into canonical Stripe requests. The marker is mutable and
is not proof of application, causation, payment, or entitlement. A separately
enabled, authorized read-only change-status endpoint can report journaled attempts;
its stored response observations are not proof of application or payment, and no
endpoint currently creates those records. A second read-only query compares
current provider price totals with the saved baseline and desired totals; it does
not establish causation, payment, or entitlements, or resolve the operation.
Authorized, paginated subscription, invoice, invoice-payment, and payment-intent
queries read current Stripe state without deriving organization allocations or
entitlements. Invoice views include Stripe's subscription parent when supplied;
its absence does not prove there is no subscription. Refund and dispute queries read reconciled SQL snapshots, which can be stale or
incomplete. Invoice-payment pages expose Stripe's reported allocations, including
partial allocations and payments other than payment intents. Payment intents,
invoice payments, and refund snapshots are not a complete payment, refund, or
dispute ledger. A development-only endpoint checks
signed Stripe webhooks and durably deduplicates them into a SQL inbox. An
optional worker processes Checkout completion and asynchronous payment events and selected refund and dispute events by
fetching current test-mode Stripe state and recording associations or snapshots. Subscription, invoice, and payment-intent events
and other unsupported event types remain unprocessed in the inbox; snapshots do not establish entitlements or a complete
payment ledger. The Checkout association includes a potentially stale session
payment-status observation, not an entitlement or proof of ongoing payment.
EF Core migrations create the payer/organization mappings, inbox,
refund and dispute snapshots, Checkout completion associations, proposal
assignments, and external-operation journal in a separate SQL database. These
pieces alone do not provide billing or paid entitlements.

For development, a payer has an authority organization. Its owner may link a
second organization only if that same user also owns the second organization.
An owner of both organizations can discover the existing payer from either
linked organization without creating a new account.
The service validates bearer tokens and recent MFA evidence and asks Identity
for current tenant access and owner status; it does not trust a submitted
organization ID as authorization. The two Identity checks and response-body
reads share a 15-second timeout; an upstream timeout returns an unavailable
response rather than granting access. The Identity checks are separate HTTP
requests, not an atomic transaction with a Billing mutation. Production needs a
reviewed cross-service authorization and revocation model, durable audit, and
database controls before these endpoints can be enabled outside Development.

## Intended direction

Follow Identity's feature-first organization within architectural boundaries.
API endpoints call application services directly; domain rules do not depend on
Stripe or persistence. Infrastructure will contain provider adapters and a
separate EF Core database. Avoid extra hosts or projects without a concrete
need. The browser application is separate from this repository.

A billing account is a candidate payer boundary for one or more organizations.
Organization access and payer authority must remain separate: belonging to an
organization does not automatically grant access to another organization's
billing data. Linking a payer and organization must require authorization from
both sides. Stripe owns payment processing and its subscription state; Billing
must own the mapping to organizations and module access.

Stripe Checkout and the customer portal are candidates for hosted payment and
account-management flows. Multiple compatible items on one Stripe subscription
can be invoiced together; independent subscriptions generally have separate
invoices. Confirm portal limitations for multi-item subscriptions before
choosing which changes the portal exposes.

Identity's tenant user list returns active organization memberships in pages,
and its tenant membership endpoint can look up up to 25 specified user IDs,
returning membership activity and version. These reads are not an atomic
billable-seat count or per-module assignment. Counting pages or relying on a
previous lookup as billing authority would race membership changes and would
not identify which module each person can use. Define billable-user status,
module assignment, and a cross-service synchronization and enforcement model
before using Identity membership to change Stripe quantities or grant access.

## Before real billing

The following are release requirements, not implemented capabilities:

- Verify and harden payer authority and organization linking, including
  cross-service authorization races and revocation. Validate access on every request.
- Define the catalog, prices, currencies, billing intervals, seat accounting,
  module entitlement rules, cancellation, proration, and payment-failure policy.
- Complete Stripe Checkout, automatic collection, and the customer portal as
	authorized, recoverable lifecycle workflows, including cancellation policy
  enforcement and entitlement changes; never accept or store card details in this API.
- Complete event processing, payment/invoice handling, operational recovery,
	and reconciliation for the bounded, signature-verified development inbox.
  The worker's transaction-owned SQL application locks and remote calls within
  transactions require production scalability and failure review.
- Use idempotent and recoverable external operations; do not assume Stripe and
  SQL can participate in one transaction.
- Complete EF Core persistence, controlled database access, observability,
  audit, rate limits, secrets management, and SQL/HTTP/provider integration tests.
- Review tax obligations, data retention, operational recovery, Azure
  deployment, and actual Stripe fees with the appropriate stakeholders.
- Exercise the complete lifecycle in Stripe test mode before production use.

Do not enable billing by trusting organization IDs supplied by a caller or by
assuming that a signed-in user is authorized to manage a payer.
