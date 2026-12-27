variable "subscription_id" {
  description = "Azure subscription containing the Billing resources."
  type        = string
}

variable "ghcr_owner" {
  description = "Lowercase GitHub user or organization that publishes this clone's Billing images."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9]([a-z0-9-]{0,37}[a-z0-9])?$", var.ghcr_owner)) && !strcontains(var.ghcr_owner, "--")
    error_message = "Provide the lowercase GitHub user or organization that owns the Billing packages."
  }
}

variable "migration_job" {
  description = "Optional manual migration job; the immutable image must already exist in GHCR."
  type = object({
    name                  = string
    identity_name         = string
    image                 = string
    workload_profile_name = optional(string)
  })
  default = null

  validation {
    condition = var.migration_job == null ? true : (
      can(regex("^[a-z][a-z0-9-]{0,30}[a-z0-9]$", var.migration_job.name)) &&
      !strcontains(var.migration_job.name, "--") &&
      can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{1,126}[A-Za-z0-9_]$", var.migration_job.identity_name)) &&
      lower(var.migration_job.identity_name) != lower(var.identity_name) &&
      can(regex("^ghcr[.]io/[a-z0-9-]+/billing-migrate@sha256:[a-f0-9]{64}$", var.migration_job.image)) &&
      startswith(var.migration_job.image, "ghcr.io/${var.ghcr_owner}/billing-migrate@sha256:") &&
      (var.migration_job.workload_profile_name == null ? true : (
        length(trimspace(var.migration_job.workload_profile_name)) > 0 &&
        var.migration_job.workload_profile_name == trimspace(var.migration_job.workload_profile_name)
      ))
    )
    error_message = "Use distinct valid job and identity names, an immutable Billing migration image in GHCR, and an optional nonempty workload profile name without surrounding whitespace."
  }
}

variable "migration_starter" {
  description = "Optional dedicated GitHub OIDC starter for the manual migration job. Creating it grants sensitive job-start access."
  type = object({
    identity_name      = string
    credential_name    = string
    subject            = string
    role_name          = string
    role_definition_id = string
    role_assignment_id = string
  })
  default = null

  validation {
    condition = var.migration_starter == null ? true : (
      var.migration_job == null ? false : try((
        can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{1,126}[A-Za-z0-9_]$", var.migration_starter.identity_name)) &&
        lower(var.migration_starter.identity_name) != lower(var.identity_name) &&
        lower(var.migration_starter.identity_name) != lower(var.migration_job.identity_name) &&
        can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{2,119}$", var.migration_starter.credential_name)) &&
        (
          can(regex("^repo:(?i:${var.ghcr_owner})/[A-Za-z0-9_.-]+:environment:development-migration$", var.migration_starter.subject)) ||
          can(regex("^repo:(?i:${var.ghcr_owner})@[0-9]+/[A-Za-z0-9_.-]+@[0-9]+:environment:development-migration$", var.migration_starter.subject))
        ) &&
        length(trimspace(var.migration_starter.role_name)) > 0 && length(var.migration_starter.role_name) <= 128 &&
        var.migration_starter.role_name == trimspace(var.migration_starter.role_name) &&
        can(regex("^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$", var.migration_starter.role_definition_id)) &&
        can(regex("^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$", var.migration_starter.role_assignment_id))
      ), false)
    )
    error_message = "The starter requires a migration job, a distinct identity, an exact GitHub development-migration environment subject, and valid role IDs."
  }
}

variable "resource_group_name" {
  description = "Resource group for the Billing app and, by default, identities; must exist unless create_resource_group is enabled."
  type        = string
}

variable "identity_resource_group_name" {
  description = "Optional existing resource group for Billing managed identities. Null uses the Billing app resource group."
  type        = string
  default     = null

  validation {
    condition = var.identity_resource_group_name == null ? true : (
      can(regex("^[A-Za-z0-9_.()-]{1,90}$", var.identity_resource_group_name)) &&
      !endswith(var.identity_resource_group_name, ".")
    )
    error_message = "Use a valid existing resource group name for the Billing identities, or leave it unset."
  }
}

variable "create_resource_group" {
  description = "Explicitly create a new Billing resource group. Leave false when using an existing group."
  type        = bool
  default     = false
}

variable "location" {
  description = "Azure region for the Billing managed identity."
  type        = string
}

variable "container_app_environment_id" {
  description = "Existing Container Apps environment with reviewed network and diagnostic configuration."
  type        = string
}

variable "deploy_api" {
  description = "Deploy the internal Billing API and its registry-secret assignment. Set false only after reviewing any existing workload removal."
  type        = bool
  default     = true
}

variable "development_registry" {
  description = "GHCR username and versioned Key Vault secret reference. The password value is never a Terraform input."
  type = object({
    username                = string
    key_vault_id            = string
    password_secret_name    = string
    password_secret_version = string
  })
  default = null

  validation {
    condition = var.development_registry == null ? (!var.deploy_api && var.migration_job == null) : (
      length(trimspace(var.development_registry.username)) > 0 &&
      var.development_registry.username == trimspace(var.development_registry.username) &&
      can(regex("^/subscriptions/[^/]+/resourcegroups/[^/]+/providers/microsoft[.]keyvault/vaults/[a-z0-9][a-z0-9-]{1,22}[a-z0-9]$", lower(var.development_registry.key_vault_id))) &&
      can(regex("^[a-zA-Z0-9-]+$", var.development_registry.password_secret_name)) &&
      can(regex("^[a-fA-F0-9]{32}$", var.development_registry.password_secret_version))
    )
    error_message = "The API and migration job require a GHCR username, Key Vault resource ID, secret name, and explicit 32-character secret version."
  }
}

variable "development_api" {
  description = "Explicit opt-in to Development-only Billing routes. All secret fields are versioned Key Vault references, never secret values."
  type = object({
    identity_authority      = string
    identity_audience       = string
    identity_origin         = string
    mfa_claim_namespace     = string
    allowed_clients         = list(string)
    trusted_proxy_addresses = list(string)
    identity_ca = optional(object({
      name    = string
      version = string
    }))
    stripe_key = optional(object({
      name    = string
      version = string
    }))
    checkout = optional(object({
      success_url = string
      cancel_url  = string
      prices      = map(string)
    }))
    webhook = optional(object({
      secret_name    = string
      secret_version = string
      processing     = optional(bool, false)
    }))
  })
  default = null

  validation {
    condition = var.development_api == null ? true : var.deploy_api && var.development_registry != null ? (
      length(var.development_api.allowed_clients) > 0 &&
      alltrue([for client in var.development_api.allowed_clients : length(trimspace(client)) > 0 && length(client) <= 256 && client == trimspace(client)]) &&
      length(var.development_api.trusted_proxy_addresses) > 0 &&
      alltrue([for address in var.development_api.trusted_proxy_addresses : can(cidrhost("${address}/32", 0)) && !strcontains(address, ":") && !contains(["0.0.0.0", "255.255.255.255"], address)]) &&
      (var.development_api.checkout == null ? true : var.development_api.stripe_key != null) &&
      (var.development_api.checkout == null ? true : (
        length(var.development_api.checkout.prices) > 0 &&
        alltrue([for module, price in var.development_api.checkout.prices :
          can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{0,99}$", module)) && !strcontains(module, "__") &&
          can(regex("^price_[A-Za-z0-9]+$", price))
        ])
      )) &&
      (var.development_api.webhook == null ? true : (!var.development_api.webhook.processing || var.development_api.stripe_key != null)) &&
      (var.development_api.stripe_key == null ? true : (
        can(regex("^[a-zA-Z0-9-]+$", var.development_api.stripe_key.name)) &&
        can(regex("^[a-fA-F0-9]{32}$", var.development_api.stripe_key.version)) &&
        lower(var.development_api.stripe_key.name) != lower(var.development_registry.password_secret_name)
      )) &&
      (var.development_api.webhook == null ? true : (
        can(regex("^[a-zA-Z0-9-]+$", var.development_api.webhook.secret_name)) &&
        can(regex("^[a-fA-F0-9]{32}$", var.development_api.webhook.secret_version)) &&
        lower(var.development_api.webhook.secret_name) != lower(var.development_registry.password_secret_name) &&
        (var.development_api.stripe_key == null ? true : lower(var.development_api.webhook.secret_name) != lower(var.development_api.stripe_key.name))
      )) &&
      (var.development_api.identity_ca == null ? true : (
        can(regex("^[a-zA-Z0-9-]+$", var.development_api.identity_ca.name)) &&
        can(regex("^[a-fA-F0-9]{32}$", var.development_api.identity_ca.version)) &&
        lower(var.development_api.identity_ca.name) != lower(var.development_registry.password_secret_name) &&
        (var.development_api.stripe_key == null ? true : lower(var.development_api.identity_ca.name) != lower(var.development_api.stripe_key.name)) &&
        (var.development_api.webhook == null ? true : lower(var.development_api.identity_ca.name) != lower(var.development_api.webhook.secret_name))
      ))
    ) : false
    error_message = "Development API configuration requires a deployed API, registry reference, clients, exact IPv4 proxy addresses, distinct versioned secrets, and valid Checkout prices and Stripe key references where required."
  }
}

variable "app_image" {
  description = "Billing API image in GHCR, pinned by SHA-256 digest."
  type        = string
  default     = null

  validation {
    condition = var.app_image == null ? !var.deploy_api : can(regex("^ghcr[.]io/[a-z0-9-]+/billing-api@sha256:[a-f0-9]{64}$", var.app_image)) && startswith(
      var.app_image, "ghcr.io/${var.ghcr_owner}/billing-api@sha256:"
    )
    error_message = "The API image must be the Billing GHCR package pinned by a lowercase SHA-256 digest."
  }
}

variable "api_name" {
  description = "Name of the internal Billing Container App."
  type        = string
}

variable "api_cpu" {
  description = "Consumption-plan vCPUs for the Billing API; memory is set to twice this value in GiB."
  type        = number
  default     = 0.25

  validation {
    condition     = var.api_cpu >= 0.25 && var.api_cpu <= 4 && floor(var.api_cpu * 4) == var.api_cpu * 4
    error_message = "Use a Consumption-plan CPU value from 0.25 to 4 in increments of 0.25; consumption-only environments allow at most 2."
  }
}

variable "api_workload_profile_name" {
  description = "Optional name of the existing Consumption workload profile for the Billing API."
  type        = string
  default     = null

  validation {
    condition     = var.api_workload_profile_name == null ? true : length(trimspace(var.api_workload_profile_name)) > 0 && var.api_workload_profile_name == trimspace(var.api_workload_profile_name)
    error_message = "Use a nonempty workload profile name without surrounding whitespace, or leave it unset."
  }
}

variable "identity_name" {
  description = "Name of the Billing API user-assigned managed identity."
  type        = string
}

variable "sql_server_id" {
  description = "Existing SQL server resource ID with reviewed networking and Entra-only authentication."
  type        = string
}

variable "database_name" {
  description = "Name of the separate Billing database; do not use an existing Identity database name."
  type        = string
  default     = "Billing"

  validation {
    condition     = length(trimspace(var.database_name)) > 0 && lower(trimspace(var.database_name)) != "identity" && var.database_name == trimspace(var.database_name)
    error_message = "Use a nonempty Billing database name without surrounding whitespace, not Identity."
  }
}

variable "database_sku" {
  description = "Explicit Azure SQL database SKU selected after reviewing pricing and availability; use GP_S_Gen5_2 for the serverless options."
  type        = string

  validation {
    condition = (
      length(trimspace(var.database_sku)) > 0 &&
      var.database_sku == trimspace(var.database_sku) &&
      (!(var.database_free_tier || var.database_billable_serverless) || var.database_sku == "GP_S_Gen5_2")
    )
    error_message = "Provide an explicit SKU without surrounding whitespace; the serverless options require GP_S_Gen5_2."
  }
}

variable "database_free_tier" {
  description = "Create a new Azure SQL free-tier serverless database that pauses when the free allowance is exhausted. Do not enable for an existing database."
  type        = bool
  default     = false
}

variable "database_billable_serverless" {
  description = "Explicitly use billable serverless compute with inactivity auto-pause, local backups and a 32 GiB maximum; this does not enable the free tier."
  type        = bool
  default     = false

  validation {
    condition     = !(var.database_billable_serverless && var.database_free_tier)
    error_message = "Choose either the free tier or billable serverless, not both."
  }
}
