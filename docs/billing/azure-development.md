# Azure development deployment

This development-only handoff is not a verified functional Billing deployment.
Do not use real customers, payment data, or live Stripe credentials. An
internal liveness-only development app has been deployed; Identity, Stripe,
workload-to-SQL connectivity, monitoring, and recovery remain unverified.
Coordinate ownership and costs with Platform, Identity, and Billing before
provisioning or changing resources. The [foundation guide](contributing.md#azure-foundation)
describes the inputs, image publication, database, and optional migration job.

## Boundaries and prerequisites

- The Platform owner supplies reviewed Container Apps, networking, DNS,
  logging, Key Vault, and SQL server resources. Shared infrastructure has its
  own lifecycle and state; Billing references it without managing it twice.
- Identity and Billing may share a SQL server, but must use separate databases,
  principals, migrations, backup and restore procedures, and state. Never run
  Billing migrations against the Identity database. Aspire orchestrates local
  development and does not provision this Terraform.
- Identity must supply a trusted issuer, audience, API origin, matching MFA
  claim namespace, and allowed human clients. Review TLS, routing, proxy trust,
  and authorization before connecting its UI. `/health` is liveness only; it
  does not verify SQL, Stripe, or end-to-end readiness.
- Use a dedicated Stripe sandbox, test prices, and a signing destination when
  needed; see the [sandbox guide](stripe-sandbox.md). API keys and webhook
  signing secrets are distinct. Store neither in Terraform inputs or state.
  The default app runs in Production with the optional Billing routes disabled.

## Deploy the foundation

Use Terraform 1.11 or newer, the committed provider lock file, and authorized
Azure credentials. Obtain reviewed shared-resource IDs, a separate Billing
database name, region, SKU, immutable image digest, and a versioned registry
secret reference from the appropriate owners. Follow the
[foundation guide](contributing.md#azure-foundation) for image provenance and
the complete input shape; do not copy another environment's identifiers or
secret values.

Use an existing secured AzureRM backend and a unique Billing development state
key. Coordinate ownership and access with the Platform owner. A separate state
key alone is not an authorization boundary: enforce data-plane access and
locking. Do not share Identity's key. Inventory shared state, plans, diagnostic
data, historical versions, and all consumers before considering backend
replacement; an unlocked state is not proof that no other writer exists.

Create a private, ignored `dev.tfbackend` at the repository root with the
approved backend details:

```hcl
resource_group_name  = "<state-resource-group>"
storage_account_name = "<state-storage-account>"
container_name       = "<existing-state-container>"
key                  = "<unique-billing-dev-state-key>"
```

The backend uses Entra authentication; the operator needs the appropriate
Storage data-plane permissions. Configure backend authentication without
putting credentials in this file. Create a private, ignored `dev.tfvars`
using the foundation guide. `create_resource_group` creates a new group only
when explicitly approved; it does not import existing resources.

After authorization, initialize and save a plan from the repository root:

```powershell
terraform -chdir=infra\terraform init -input=false -lockfile=readonly -backend-config=..\..\dev.tfbackend
terraform -chdir=infra\terraform plan -input=false -var-file=..\..\dev.tfvars -out=dev.tfplan
terraform -chdir=infra\terraform show dev.tfplan
```

Initialization and planning access live Azure and can affect backend metadata
or locks. State and saved plans can contain sensitive information; protect
them as secrets. Review changes, replacements, role assignments,
shared-resource effects, and costs. Stop on unexpected drift or destruction.
Only after explicit approval apply the reviewed, current plan with
`terraform -chdir=infra\terraform apply dev.tfplan`; regenerate and review a
stale plan. Database migrations and SQL permissions require the separately
approved [migration procedure](contributing.md#optional-manual-migration-job).

## Optional Development API

`development_api` defaults to null. Setting it explicitly selects the
Development host and enables payer endpoints. Authorization, owner checks, and
recent MFA remain mandatory. Do not enable this option until the existing
Identity configuration and real MFA behavior are independently verified.
The [development endpoint guide](contributing.md#optional-development-endpoints)
documents additional settings and limitations.

For an approved isolated environment, the protected private variable file may
use the following placeholder shape. Omit `checkout` to keep Checkout off and
omit `webhook` to keep webhook ingestion and its worker off. Secret values are
provisioned and rotated outside Terraform; use distinct secret names and
explicit versions.

```hcl
development_api = {
  identity_authority      = "<trusted-https-issuer-origin-ending-in-slash>"
  identity_audience       = "<identity-api-audience>"
  identity_origin         = "<trusted-https-identity-origin-ending-in-slash>"
  mfa_claim_namespace     = "<approved-https-mfa-claim-namespace-ending-in-slash>"
  allowed_clients         = ["<approved-human-client-id>"]
  trusted_proxy_addresses = ["<reviewed-immediate-proxy-ipv4-address>"]
  # Optional: use only for an Identity origin with a private CA.
  identity_ca = {
    name    = "<identity-ca-secret-name>"
    version = "<32-character-secret-version>"
  }
  stripe_key = {
    name    = "<test-key-secret-name>"
    version = "<32-character-secret-version>"
  }
  checkout = {
    success_url = "<trusted-https-success-url>"
    cancel_url  = "<trusted-https-cancel-url>"
    prices      = { example = "<sandbox-recurring-price-id>" }
  }
  webhook = {
    secret_name    = "<signing-secret-name>"
    secret_version = "<32-character-secret-version>"
    processing     = false
  }
}
```

Checkout and webhook processing require a Stripe test-key reference. A vault
reference does not prove that the secret is reachable or contains an appropriate
test credential. The SQL owner must separately provision and verify the
least-privilege Billing runtime principal, migration identity, schema, and
network access.

`trusted_proxy_addresses` contains exact IPv4 addresses of the immediate
proxies reaching the container, not client addresses or arbitrary CIDRs. The
development API accepts `X-Forwarded-Proto` only from these addresses, one hop.
Verify that only reviewed ingress can connect, strips client-supplied forwarding
headers, and sets the scheme from TLS. If this cannot be guaranteed, do not
enable the API or use trust-all forwarding. These controls have not been
verified against the actual Container Apps network.

Omit `identity_ca` when the Identity origin uses the system trust store.
For a private Identity CA, store exactly one PEM CA certificate, without its
private key, as a distinct versioned secret in the registry's Key Vault.
Terraform grants the Billing API identity access only to that secret and
mounts it as a file. The Identity client trusts only that CA for this origin;
certificate chain, server usage, validity, and hostname checks remain enabled.
Auth0 and other clients continue using system trust. The private CA policy
does not check revocation; replace the trusted CA and rotate affected
certificates if it is compromised. Changing the secret version creates a new
app revision. Verify the actual hostname, CA, and connectivity before use.

Ingress remains internal. A separately restricted HTTPS edge could expose only
the Stripe webhook. Identity's opt-in TLS-verified `/billing-api/v1` proxy is
another candidate, but it exposes the wider Billing API prefix, not just the
webhook. Verify the actual Billing ingress FQDN, DNS, TLS, reachability,
immediate proxy, route exposure, and header sanitization before setting
Identity's `billing_api_upstream` or enabling either edge. A webhook relies on
its Stripe signature and test-mode checks; account routes still require bearer
authorization, owner checks, and recent MFA.

Billing's `api_ingress_fqdn` output reports the deployed app's ingress hostname,
not the shared environment's DNS suffix; it is null when the API is absent.
After verifying its DNS, TLS and reachability from Identity, use the hostname
without a scheme or path for Identity's `billing_api_upstream`. The output
alone does not establish connectivity or authorization.

`webhook.processing = true` starts the reconciliation worker and keeps at
least one replica running, with associated cost. Ingestion alone does not
process events. Review supported events, backlog, recovery, monitoring, SQL
permissions, and pricing before enabling it.

## Verify the target environment

Verify image provenance, internal ingress, managed identities, SQL and vault
connectivity, diagnostics, alert delivery, backups, and restore independently.
Test Auth0, Stripe test-mode operations, webhook signature and actual delivery,
and Identity UI authorization with test accounts before claiming the
integration works. Mock tests, a successful plan, and a liveness response do not
establish payment or service readiness.
