# Billing API implementation roadmap

This roadmap records the agreed work for completing the Billing API. Update the
status and verification evidence as work progresses. A completed phase must be
implemented and verified; a successful build or an accepted webhook alone does
not establish that a billing workflow is complete.

The subscription and billing UI is planned in Identity's existing web
application, not in this repository. Use Stripe for prices, billing calculations,
payments, invoices, and supported hosted self-service. Billing owns payer
authorization, organization and user seat allocation, and reliable coordination
with Stripe and Identity. Do not retain legacy behavior solely for backward
compatibility: the service has not been deployed.

| Phase | Status | Completion criteria |
| --- | --- | --- |
| 1. Foundation | Complete | Reviewed Stripe overlap and the simplification changes; the solution build, 306 unit tests, 168 integration tests, strict documentation build, and EF model check passed. |
| 2. Sandbox lifecycle | In progress | Verify signed webhook delivery and processing, authorized Checkout and payment-method updates, and cancellation in Stripe test mode. |
| 3. Seats and access | In progress | Define and implement organization/module seat assignments, Identity membership synchronization, and enforceable access; evaluate Stripe Entitlements. |
| 4. Subscription changes | In progress | Safely submit, reconcile, and recover authorized multi-product module and seat changes using Stripe's billing calculations. Sandbox provider observations are recorded in the [sandbox guide](stripe-sandbox.md); the Billing mutation remains unimplemented. |
| 5. Lifecycle and operations | Not complete | Complete needed payment and cancellation handling, operational recovery, auditing, and monitoring without duplicating Stripe features. |
| 6. Release hardening | In progress | Address authorization and revocation, secure configuration, persistence, observability, and production-focused tests; verify the complete sandbox lifecycle. Customer and hosted-session creation and Checkout reads have bounded Stripe request deadlines; the remaining hardening is outstanding. |
| 7. Deployment and handoff | Not complete | Follow Identity's relevant Terraform, Azure, CI/CD, and documentation conventions; validate deployment artifacts and API contracts. A migration image is smoke-tested against disposable SQL; an approved deployment workflow and actual Azure validation remain outstanding. |
| 8. Identity subscription UI | In progress | Implement and test Billing integration in Identity's web application; verify the authorized sandbox lifecycle without weakening MFA. |

## Identity web integration plan

The existing Identity account navigation has a **Subscriptions** placeholder.
Keep that label initially and use that page for billing and subscription
management; revisit the label if usability testing shows that people cannot
find invoices or payment settings. The implementation belongs in the Identity
repository and should follow its React, Material UI, React Query, routing,
accessibility, and test conventions.

The Identity working tree now has an opt-in, Vite-only experiment for
selecting an owned organization, discovering or explicitly setting up its
payer, linking other owned organizations, reading subscription statuses and
invoices, initiating a single-module test-mode Checkout, and opening restricted
payment-method and cancellation portal sessions through a separate local
proxy. It does not grant access or configure a deployed proxy. The real
authenticated flow remains unverified. An optional read shows the recorded
Checkout session's point-in-time provider and payment statuses; it does not
establish reconciliation or access.

1. Define the payer journey and API contracts: select an authorized
   organization, discover or create its billing account, link other authorized
   organizations, and handle missing, forbidden, unavailable, and empty states.
   The Billing API, not the UI, remains the authority for payer and
   organization access. Do not assume every organization member is an owner.
2. Design a dedicated same-origin Billing proxy route for both Vite and the
   deployed web server. Identity currently sends `/v1` to its own API; Billing
   must not accidentally be routed there. Keep upstreams fixed and trusted,
   verify TLS and forwarded HTTPS behavior, and test path rewriting, failure,
   and isolation without making an open proxy. Review reachability to Billing's
   internal app and any proposed infrastructure changes before deployment.
3. Implement a typed Billing client and screens for the capabilities actually
   enabled: account and organization association, module selection, Checkout,
   subscription and invoice views, payment-method update, and cancellation.
   Follow Identity's token, error, loading, pagination, and cache-clearing
   patterns; validate the token audience and client authorization with both
   APIs. Keep tokens out of URLs and persistent browser storage. Never put
   Stripe credentials in the browser. The current module catalog returns codes,
   not a priced product catalog; define and implement a trustworthy display
   contract before showing prices.
4. Make unavailable and incomplete capabilities explicit. Do not offer
   subscription changes or enforceable seat management until their backend
   workflows are implemented and reconciled. A Checkout redirect, webhook
   acknowledgement, preview, or journal status is not proof of payment,
   entitlement, or a completed change. Handle ambiguous outcomes and retries
   according to the API's idempotency contracts, without creating duplicate
   purchases.
5. Add focused mocked client, component, navigation, accessibility, and proxy
   tests, including non-owner access, expired authentication, Billing's
   `mfa-required` response, provider failures, and interrupted hosted flows.
   Run Identity's existing lint, test, build, and relevant proxy checks. Mocked
   tests and browser previews can proceed without enabling Auth0 MFA.
6. Only when the operator chooses to enable recent MFA for an authorized test
   user, verify in a browser the Billing-created Checkout, payment-method
   update, cancellation, signed webhook delivery, and successful reconciliation
   against a dedicated sandbox. Test the MFA-required path without bypassing the
   server check. Neither the UI nor the local or Azure lifecycle is signed off
   until the real flows and their prerequisites have been verified.

For deployment, follow Identity's separate protected migration and application
deployment stages, with appropriately scoped OIDC and managed identities,
reviewed immutable GHCR images, and verified backups. Keep the current Billing
approval gates intact. Review the actual plan, shared-resource impact, and costs
before changing Azure; a disabled foundation alone is not a functional Billing
deployment.

The experimental initial Checkout UI keeps the operation and purchase
parameters in tab-scoped storage for same-tab retries and blocks resumption
when a recorded proposal does not match. The API can explicitly resume an
authorized, still-current journaled operation using its proposal and original
operation ID, but the UI does not yet expose this cross-device recovery. A
missing proposal or session is not proof that a provider session does not
exist; without a recorded proposal, operator reconciliation is still required.
Do not start a different purchase while the outcome is uncertain.
Replacement attempts and multi-item purchases are not offered. The catalog
provides codes rather than prices, so the UI directs users to review prices in
Stripe. Do not present the incomplete workflow as ready until recovery and the
real authenticated lifecycle are verified.

## Current state and next steps

- The Stripe test prices and the configured payment-method portal were checked
  against the sandbox. A separate local database has the clean initial migration.
- An undeployed Terraform foundation describes a separate Billing database and an
  internal, billing-disabled Container App using shared Azure infrastructure.
  Mocked plan tests and CI do not establish that Azure resources exist or work.
- A manually approved image-publication workflow builds, tests, and scans both
  release images before publishing immutable digests. It does not configure or
  deploy Azure, run migrations, or enable Billing; GitHub environment protection
  and real workflow validation are still required.
- Identity trust settings were copied to Billing's local User Secrets. Identity's
  Development settings leave tenant MFA enforcement off unless overridden;
  Billing requires recent MFA evidence. Do not weaken this check for testing.
- Stripe CLI forwarding was verified with an isolated, temporary local host:
  a signed test Checkout event reached the inbox and the worker scheduled a
  retry because the CLI fixture had no Billing Checkout association. This is
  not successful reconciliation of an authorized Checkout. The temporary host
	and forwarder were stopped, and their signing secret was not persisted. The
  sandbox had no Stripe v1 webhook endpoints or v2 event destinations when
  inspected; forwarding or a new destination is still needed for delivery.
- A real Checkout payment and a complete portal lifecycle have not been
  verified. A provider-only sandbox test confirmed that creating a restricted
  cancellation session leaves a synthetic subscription unchanged; it did not
  exercise the hosted customer action or Billing authorization. Subscription
  changes, seat enforcement, and entitlement handling are not implemented.
  Routes remain Development-only and test-mode-only.
- As an initial phase 6 hardening step, Identity's tenant and owner checks now
  share a 15-second deadline that also covers reading the response body. Tests
  cover stalled responses and caller cancellation. This does not resolve the
  cross-service authorization and revocation races.
- An opt-in Development-only database health probe reports bounded SQL
  connectivity independently of process liveness. It does not establish schema,
  provider, worker, or end-to-end billing readiness; production monitoring and
  alerting remain incomplete.
- The Development webhook worker emits bounded, identifier-free counters for
  committed processing, retry and failure outcomes, completed worker cycles,
	and transient database failures. A restricted, manual SQL query reports the
  inbox backlog separately from unsupported event types. Export, alerts,
  automated backlog monitoring, and production readiness remain outstanding.
- An opt-in Development-only experiment records user assignments under the
  original Checkout proposal's organization/module limits. SQL serializes
	competing writes; Identity membership is checked and its identifier recorded
  on assignment. The new migration refuses existing assignments rather than
  inventing membership identifiers or deleting records. This is not
  an entitlement or paid capacity: payment, later Stripe changes, membership
  revocation, and cross-service authorization races remain unresolved. Do not
  use it for access decisions. Phase 3 remains incomplete.
- Assignment checks payer and organization authority again and verifies the
  same active Identity membership immediately before the SQL write. These are
  separate point-in-time checks, not a reservation: authorization or membership
  can still change before or after the write.
- An owner can explicitly reconcile a bounded page of proposal assignments
  against Identity membership IDs. Identity errors do not cause deletion;
  authority is checked again before mutation, and SQL row versions fence
  changed or recreated assignments. This is not automatic synchronization,
  does not remove disabled users or inactive memberships, and does not establish
  access. Run another scan for concurrent additions.
- An unregistered test-mode provider reader retrieves an owned subscription and
  its expanded latest invoice. A synthetic sandbox subscription returned a paid
  invoice through that reader; this point-in-time observation does not prove
  paid capacity for an allocation or establish continuing access. Current
  allocations, membership revocation, and subscription-change reconciliation
  still need a coordinated design before an access endpoint can be exposed.
- An unregistered test-mode invoice-line reader checks invoice ownership and
  records subscription item, invoice item, price, integral quantity, signed
  amount, proration flag, and period. It rejects incomplete pages and invoices
  exceeding 100 lines, and flags separate invoice-item lines. Synthetic sandbox
  tests exercised an initial charge, an added item, and a recovered quantity
  increase. These separate reads are not atomic and do not resolve prorations,
  subsequent updates, refunds, or paid access.
- An unregistered Identity reader can resolve the authenticated user's active
  organization membership and local user identifier through Identity's existing
  current-user endpoints. Both requests share a bounded deadline. These separate
  reads are not atomic, do not synchronize revocations, and do not grant access;
  an enforceable seat workflow still needs a current allocation and a policy for
  cross-service state changes.
- An unregistered submission coordinator now connects the canonical change
  request, durable lease, and provider adapter. A failed or uncertain provider
  call retains the fence; a recorded response is not proof of application or
  payment. An unregistered orchestration layer checks payer and organization
  authority, the original Checkout basis, current provider items, and prices
  before a first submission. It rechecks authority and the recorded Checkout
  basis after provider preflight; a retry reauthorizes the saved allocation and
  uses the exact persisted request. These are point-in-time checks, not a reservation.
  Reconciliation, recovery, a current allocation after a change, and a safe
  mutation endpoint remain incomplete.
- The authorized change-status query can count up to two signed inbox
  `invoice.created` events whose request key, customer, and subscription match
  the journaled change. A SQL computed index also covers previously stored
  events. The count is only receipt correlation: delivery may be missing, and
	it does not prove payment or application, grant access, or release a fence.
  If exactly one event matches, the authorized status reads the owned invoice
  from Stripe and may return its sensitive hosted URL while it is open. The
  observation is not a guarantee of application or successful recovery.
- Stripe's [pending-update documentation](https://docs.stripe.com/billing/subscriptions/pending-updates)
  describes updates that apply without an invoice, replacement or expiration of
  pending updates, and paused-subscription resumption that can apply an update
  without successful payment. A returned subscription, a pending-update marker,
  or a single latest-invoice observation must not be treated as conclusive
  application and payment evidence for an allocation.
- The invoice preview and planned submission now use Stripe's `always_invoice`
  proration behavior. An isolated sandbox test confirmed the preview does not
  itself modify the subscription or latest invoice. The estimate is not a
  guaranteed immediate charge or a reservation.
- Full local lifecycle sign-off is deferred until an authorized Identity test
  user can complete recent MFA. At that point, verify a real Billing-created
  Checkout, payment-method update, cancellation, and successful reconciliation.
  Continue automated tests and non-mutating preparation in the meantime; do not
  bypass the MFA requirement, alter another process, or delete an existing
  database to perform these tests.
- Identity's reference infrastructure uses Terraform with separate environment
  state, managed identities and Key Vault, and GitHub Actions OIDC with protected
  deployment environments. Database migration is a separately approved workflow.
  Treat those files as patterns, not proof that Billing infrastructure is deployed.
- An optional, manual Terraform migration job uses a separate managed identity,
  a GHCR digest and versioned Key Vault registry credential, one replica, and no
  automatic retries. A manually approved workflow checks a separately trusted
  image and job configuration, but cannot establish image provenance or
  serialize external Azure actors. SQL user provisioning, actual GitHub
  protections, image provenance, and real Azure validation remain outstanding;
  the job is disabled by default and has not run in Azure.
- [Pull request #3](https://github.com/The-Dev-Desk/billing-service/pull/3)
  added a container CI build and smoke test. Terraform, Azure deployment, and
  the rest of phase 7 remain incomplete.
- Manual development webhook recovery records the operator's database identities,
  reason, event type, and prior failure atomically with requeuing. This is not a
  tamper-proof audit or proof of successful processing; independent SQL auditing,
  restricted permissions, retention, and production recovery remain outstanding.
- [Pull request #27](https://github.com/The-Dev-Desk/billing-service/pull/27)
  integrates the experimental seat and subscription-change foundations with
  image publication, webhook operations, and recovery auditing. It does not
  complete phase 3 or 4.

## Delivery and cost guardrails

Use the established short-lived branch and pull-request workflow and commit
coherent, verified milestones. Preserve unrelated working-tree changes and never
commit secrets or customer data. Follow Identity's established patterns where
they apply, without adding unnecessary services. Use SendGrid only if the API
actually needs email that Stripe does not already provide.

Stripe processing, Billing, optional features, and Azure resources may incur
costs. Verify pricing for the account, region, and contract before enabling a
paid feature or provisioning resources; do not assume Stripe features reduce
fees. Keep live billing and Azure deployment disabled until explicitly approved.
