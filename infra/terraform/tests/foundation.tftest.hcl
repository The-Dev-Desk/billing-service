mock_provider "azurerm" {
  mock_resource "azurerm_user_assigned_identity" {
    override_during = plan
    defaults = {
      id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.ManagedIdentity/userAssignedIdentities/billing-api"
      principal_id = "00000000-0000-0000-0000-000000000001"
      client_id    = "00000000-0000-0000-0000-000000000004"
    }
  }
}

run "development_api_uses_references_and_internal_ingress" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      stripe_key              = { name = "stripe-test-key", version = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
      checkout = {
        success_url = "https://ui.example/success"
        cancel_url  = "https://ui.example/cancel"
        prices      = { reports = "price_example" }
      }
      webhook = { secret_name = "stripe-webhook", secret_version = "cccccccccccccccccccccccccccccccc", processing = true }
    }
  }

  assert {
    condition = (
      !azurerm_container_app.api[0].ingress[0].external_enabled &&
      azurerm_container_app.api[0].template[0].min_replicas == 1 &&
      local.development_environment["Billing__Identity__AllowedClients__0"] == "client-example" &&
      local.development_environment["Billing__TrustedProxyAddresses__0"] == "10.1.2.3" &&
      local.development_environment["Billing__Checkout__Prices__reports"] == "price_example" &&
      strcontains(local.development_environment["ConnectionStrings__Billing"], "Authentication=Active Directory Managed Identity;") &&
      strcontains(local.development_environment["ConnectionStrings__Billing"], "Database=Billing;") &&
      azurerm_role_assignment.development_secret["stripe-key"].scope == "${var.development_registry.key_vault_id}/secrets/stripe-test-key" &&
      azurerm_role_assignment.development_secret["webhook-signing"].scope == "${var.development_registry.key_vault_id}/secrets/stripe-webhook" &&
      !contains(keys(local.development_secrets), "identity-ca") &&
      !contains(keys(local.development_environment), "Billing__Identity__TrustCaFile") &&
      length(azurerm_container_app.api[0].secret) == 3 &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.secret_name if setting.name == "Billing__Stripe__SecretKey"]) == "stripe-key" &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.secret_name if setting.name == "Billing__Stripe__WebhookSecret"]) == "webhook-signing" &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.value if setting.name == "ASPNETCORE_ENVIRONMENT"]) == "Development" &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.value if setting.name == "Billing__WebhookProcessing__Enabled"]) == "true"
    )
    error_message = "Development must use managed SQL identity, versioned secret references and internal ingress."
  }
}

run "development_api_uses_versioned_identity_ca" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      identity_ca             = { name = "identity-ca", version = "dddddddddddddddddddddddddddddddd" }
    }
  }
  assert {
    condition = (
      azurerm_role_assignment.development_secret["identity-ca"].scope == "${var.development_registry.key_vault_id}/secrets/identity-ca" &&
      one([for secret in azurerm_container_app.api[0].secret : secret.key_vault_secret_id if secret.name == "identity-ca"]) == "${local.vault_url}/secrets/identity-ca/dddddddddddddddddddddddddddddddd" &&
      local.development_environment["Billing__Identity__TrustCaFile"] == "/tmp/identity-ca.pem" &&
      local.development_environment["Billing__Identity__TrustCaRevision"] == sha256(jsonencode(var.development_api.identity_ca)) &&
      one([for volume in azurerm_container_app.api[0].template[0].volume : volume.storage_type if volume.name == "identity-ca"]) == "Secret" &&
      one([for mount in azurerm_container_app.api[0].template[0].container[0].volume_mounts : mount.path if mount.name == "identity-ca"]) == "/tmp/identity-ca.pem"
    )
    error_message = "Private Identity CA trust must use a versioned, secret-scoped reference and mounted file."
  }
}

run "development_rejects_reused_identity_ca_secret" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      identity_ca             = { name = "stripe-test-key", version = "dddddddddddddddddddddddddddddddd" }
      stripe_key              = { name = "stripe-test-key", version = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
    }
  }
  expect_failures = [var.development_api]
}

run "development_rejects_unversioned_identity_ca" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      identity_ca             = { name = "identity-ca", version = "latest" }
    }
  }
  expect_failures = [var.development_api]
}

run "development_rejects_checkout_without_key" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      checkout                = { success_url = "https://ui.example/success", cancel_url = "https://ui.example/cancel", prices = {} }
    }
  }
  expect_failures = [var.development_api]
}

run "development_webhook_ingestion_without_worker" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      webhook                 = { secret_name = "stripe-webhook", secret_version = "cccccccccccccccccccccccccccccccc" }
    }
  }
  assert {
    condition = (
      azurerm_container_app.api[0].template[0].min_replicas == 0 &&
      length(azurerm_role_assignment.development_secret) == 1 &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.value if setting.name == "Billing__Webhooks__Enabled"]) == "true" &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.value if setting.name == "Billing__WebhookProcessing__Enabled"]) == "false" &&
      one([for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.value if setting.name == "Billing__Checkout__Enabled"]) == "false"
    )
    error_message = "Webhook ingestion alone must not enable Checkout or the worker."
  }
}

run "development_rejects_proxy_range" {
  command = plan
  variables {
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["0.0.0.0/0"]
    }
  }
  expect_failures = [var.development_api]
}

mock_provider "azapi" {}

run "api_ingress_output_uses_container_app_fqdn" {
  command = plan

  override_resource {
    target          = azurerm_container_app.api[0]
    override_during = plan
    values = {
      ingress = {
        fqdn = "billing-api.internal.example.test"
      }
    }
  }

  assert {
    condition     = output.api_ingress_fqdn == "billing-api.internal.example.test"
    error_message = "The API ingress output must be the Container App ingress FQDN."
  }
}

variables {
  subscription_id              = "00000000-0000-0000-0000-000000000000"
  ghcr_owner                   = "example"
  resource_group_name          = "example"
  location                     = "westus3"
  container_app_environment_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.App/managedEnvironments/shared"
  development_registry = {
    username                = "example"
    key_vault_id            = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.KeyVault/vaults/example"
    password_secret_name    = "ghcr-password"
    password_secret_version = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
  }
  app_image     = "ghcr.io/example/billing-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  api_name      = "billing-api"
  identity_name = "billing-api-identity"
  sql_server_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.Sql/servers/example"
  database_sku  = "GP_S_Gen5_2"
}

run "foundation_is_internal_and_disabled" {
  command = plan

  assert {
    condition = (
      length(azurerm_resource_group.billing) == 0 &&
      azurerm_user_assigned_identity.api.resource_group_name == var.resource_group_name &&
      azurerm_mssql_database.billing[0].name == "Billing" &&
      azurerm_mssql_database.billing[0].server_id == var.sql_server_id &&
      azurerm_mssql_database.billing[0].sku_name == var.database_sku &&
      length(azapi_resource.free_billing_database) == 0 &&
      azurerm_role_assignment.registry_secret[0].scope == "${var.development_registry.key_vault_id}/secrets/ghcr-password" &&
      azurerm_role_assignment.registry_secret[0].role_definition_name == "Key Vault Secrets User" &&
      azurerm_role_assignment.registry_secret[0].principal_id == azurerm_user_assigned_identity.api.principal_id &&
      contains(azurerm_container_app.api[0].identity[0].identity_ids, azurerm_user_assigned_identity.api.id) &&
      azurerm_container_app.api[0].registry[0].server == "ghcr.io" &&
      azurerm_container_app.api[0].registry[0].username == var.development_registry.username &&
      azurerm_container_app.api[0].registry[0].password_secret_name == "registry-password" &&
      one(azurerm_container_app.api[0].secret).name == "registry-password" &&
      one(azurerm_container_app.api[0].secret).identity == azurerm_user_assigned_identity.api.id &&
      one(azurerm_container_app.api[0].secret).key_vault_secret_id == "https://example.vault.azure.net/secrets/ghcr-password/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    )
    error_message = "The foundation must use a separate Billing database and a versioned, secret-scoped GHCR credential."
  }

  assert {
    condition = (
      !azurerm_container_app.api[0].ingress[0].external_enabled &&
      !azurerm_container_app.api[0].ingress[0].allow_insecure_connections &&
      azurerm_container_app.api[0].ingress[0].target_port == 8080 &&
      azurerm_container_app.api[0].workload_profile_name == null &&
      azurerm_container_app.api[0].template[0].min_replicas == 0 &&
      azurerm_container_app.api[0].template[0].max_replicas == 1 &&
      azurerm_container_app.api[0].template[0].container[0].cpu == 0.25 &&
      azurerm_container_app.api[0].template[0].container[0].memory == "0.5Gi" &&
      azurerm_container_app.api[0].template[0].container[0].image == var.app_image &&
      azurerm_container_app.api[0].template[0].container[0].liveness_probe[0].path == "/health"
    )
    error_message = "The API must use internal TLS-only ingress, the pinned image and the liveness endpoint."
  }

  assert {
    condition = alltrue([
      for name, value in {
        ASPNETCORE_ENVIRONMENT              = "Production"
        ASPNETCORE_URLS                     = "http://+:8080"
        Billing__Accounts__Enabled          = "false"
        Billing__Webhooks__Enabled          = "false"
        Billing__WebhookProcessing__Enabled = "false"
      } : lookup({ for setting in azurerm_container_app.api[0].template[0].container[0].env : setting.name => setting.value }, name, null) == value
    ])
    error_message = "The deployed foundation must run in Production with billing and webhook routes disabled."
  }

  assert {
    condition     = length(azurerm_container_app_job.migration) == 0 && length(azurerm_user_assigned_identity.migration) == 0
    error_message = "The migration job and its identity must be disabled by default."
  }

  assert {
    condition = (
      length(azurerm_user_assigned_identity.migration_starter) == 0 &&
      length(azurerm_federated_identity_credential.migration_starter) == 0 &&
      length(azurerm_role_definition.migration_starter) == 0 &&
      length(azurerm_role_assignment.migration_starter) == 0
    )
    error_message = "The sensitive migration starter must be disabled by default."
  }
}

run "database_identity_stage_omits_workload" {
  command = plan

  variables {
    deploy_api           = false
    app_image            = null
    development_registry = null
    database_free_tier   = true
  }

  assert {
    condition = (
      length(azurerm_container_app.api) == 0 &&
      length(azurerm_role_assignment.registry_secret) == 0 &&
      length(azurerm_container_app_job.migration) == 0 &&
      length(azurerm_user_assigned_identity.migration) == 0 &&
      azurerm_user_assigned_identity.api.name == var.identity_name &&
      azapi_resource.free_billing_database[0].name == var.database_name &&
      output.api_id == null &&
      output.api_ingress_fqdn == null
    )
    error_message = "The initial stage must create only the Billing database and API identity, without workload or registry access."
  }
}

run "development_configuration_requires_deployed_api" {
  command = plan

  variables {
    deploy_api = false
    app_image  = null
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      stripe_key              = { name = "stripe-test-key", version = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
    }
  }
  expect_failures = [var.development_api]
}

run "development_configuration_requires_registry" {
  command = plan

  variables {
    deploy_api           = false
    app_image            = null
    development_registry = null
    development_api = {
      identity_authority      = "https://issuer.example/"
      identity_audience       = "https://api.example/"
      identity_origin         = "https://identity.example/"
      mfa_claim_namespace     = "https://claims.example/"
      allowed_clients         = ["client-example"]
      trusted_proxy_addresses = ["10.1.2.3"]
      stripe_key              = { name = "stripe-test-key", version = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" }
    }
  }
  expect_failures = [var.development_api]
}

run "api_requires_registry_and_image" {
  command = plan

  variables {
    app_image            = null
    development_registry = null
  }
  expect_failures = [var.app_image, var.development_registry]
}

run "migration_requires_registry_even_without_api" {
  command = plan

  variables {
    deploy_api           = false
    app_image            = null
    development_registry = null
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [var.development_registry]
}

run "billing_resource_group_is_explicit" {
  command = plan
  variables {
    create_resource_group        = true
    resource_group_name          = "rg-example-billing-dev"
    container_app_environment_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg-example-accounts-dev/providers/Microsoft.App/managedEnvironments/accounts"
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }

  override_resource {
    target          = azurerm_user_assigned_identity.migration[0]
    override_during = plan
    values = {
      id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.ManagedIdentity/userAssignedIdentities/billing-migration"
      principal_id = "00000000-0000-0000-0000-000000000002"
      client_id    = "00000000-0000-0000-0000-000000000003"
    }
  }

  assert {
    condition = (
      one(azurerm_resource_group.billing).name == var.resource_group_name &&
      azurerm_user_assigned_identity.api.resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app.api[0].resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app.api[0].container_app_environment_id == var.container_app_environment_id &&
      azurerm_user_assigned_identity.migration[0].resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app_job.migration[0].resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app_job.migration[0].container_app_environment_id == var.container_app_environment_id &&
      azurerm_mssql_database.billing[0].server_id == var.sql_server_id
    )
    error_message = "The opt-in Billing resource group must host the app and identity without moving the shared SQL server."
  }

  assert {
    condition     = azurerm_container_app_job.migration[0].workload_profile_name == null
    error_message = "The migration workload profile must remain unset by default."
  }
}

run "free_tier_creates_new_serverless_database" {
  command = plan

  variables {
    database_free_tier = true
  }

  assert {
    condition = (
      length(azurerm_mssql_database.billing) == 0 &&
      azapi_resource.free_billing_database[0].parent_id == var.sql_server_id &&
      azapi_resource.free_billing_database[0].name == var.database_name &&
      azapi_resource.free_billing_database[0].body.sku.name == "GP_S_Gen5" &&
      azapi_resource.free_billing_database[0].body.sku.capacity == 2 &&
      azapi_resource.free_billing_database[0].body.properties.useFreeLimit &&
      azapi_resource.free_billing_database[0].body.properties.freeLimitExhaustionBehavior == "AutoPause" &&
      azapi_resource.free_billing_database[0].body.properties.autoPauseDelay == 60 &&
      azapi_resource.free_billing_database[0].body.properties.minCapacity == 0.5 &&
      azapi_resource.free_billing_database[0].body.properties.maxSizeBytes == 34359738368 &&
      azapi_resource.free_billing_database[0].body.properties.requestedBackupStorageRedundancy == "Local"
    )
    error_message = "A new free-tier database must use serverless compute and pause at the free limit."
  }
}

run "free_tier_rejects_other_skus" {
  command = plan

  variables {
    database_free_tier = true
    database_sku       = "S0"
  }
  expect_failures = [var.database_sku]
}

run "billable_serverless_auto_pauses" {
  command = plan

  variables {
    database_billable_serverless = true
  }

  assert {
    condition = (
      length(azapi_resource.free_billing_database) == 0 &&
      azurerm_mssql_database.billing[0].auto_pause_delay_in_minutes == 15 &&
      azurerm_mssql_database.billing[0].min_capacity == 0.5 &&
      azurerm_mssql_database.billing[0].max_size_gb == 32 &&
      azurerm_mssql_database.billing[0].storage_account_type == "Local"
    )
    error_message = "The explicitly billable serverless database must use the requested cost controls."
  }
}

run "reject_conflicting_serverless_modes" {
  command = plan

  variables {
    database_free_tier           = true
    database_billable_serverless = true
  }
  expect_failures = [var.database_billable_serverless]
}

run "billable_serverless_rejects_other_skus" {
  command = plan

  variables {
    database_billable_serverless = true
    database_sku                 = "S0"
  }
  expect_failures = [var.database_sku]
}

run "billing_workloads_can_preserve_existing_identities" {
  command = plan
  variables {
    resource_group_name          = "rg-example-accounts-dev"
    identity_resource_group_name = "rg-example-foundation-dev"
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }

  assert {
    condition = (
      azurerm_user_assigned_identity.api.resource_group_name == var.identity_resource_group_name &&
      azurerm_user_assigned_identity.migration[0].resource_group_name == var.identity_resource_group_name &&
      azurerm_container_app.api[0].resource_group_name == var.resource_group_name &&
      azurerm_container_app_job.migration[0].resource_group_name == var.resource_group_name
    )
    error_message = "Moving Billing workloads must not require moving their managed identities."
  }
}

run "reject_invalid_identity_resource_group" {
  command = plan
  variables {
    identity_resource_group_name = "invalid/group"
  }
  expect_failures = [var.identity_resource_group_name]
}

run "api_consumption_size_is_configurable" {
  command = plan
  variables {
    api_cpu = 1.25
  }
  assert {
    condition = (
      azurerm_container_app.api[0].template[0].container[0].cpu == 1.25 &&
      azurerm_container_app.api[0].template[0].container[0].memory == "2.5Gi"
    )
    error_message = "The API must use the configured Consumption-plan CPU and matching memory."
  }
}

run "api_workload_profile_is_configurable" {
  command = plan
  variables {
    api_workload_profile_name = "Consumption"
  }
  assert {
    condition     = azurerm_container_app.api[0].workload_profile_name == "Consumption"
    error_message = "The API must use the explicitly selected workload profile."
  }
}

run "reject_blank_api_workload_profile" {
  command = plan
  variables {
    api_workload_profile_name = " "
  }
  expect_failures = [var.api_workload_profile_name]
}

run "reject_invalid_api_consumption_size" {
  command = plan
  variables {
    api_cpu = 0.3
  }
  expect_failures = [var.api_cpu]
}

run "api_consumption_size_allows_workload_profile_maximum" {
  command = plan
  variables {
    api_cpu = 4
  }
  assert {
    condition = (
      azurerm_container_app.api[0].template[0].container[0].cpu == 4 &&
      azurerm_container_app.api[0].template[0].container[0].memory == "8Gi"
    )
    error_message = "The workload-profile Consumption maximum must use the matching memory size."
  }
}

run "reject_api_consumption_size_above_maximum" {
  command = plan
  variables {
    api_cpu = 4.25
  }
  expect_failures = [var.api_cpu]
}

run "migration_job_is_manual_and_separate" {
  command = plan
  variables {
    migration_job = {
      name                  = "billing-migrate"
      identity_name         = "billing-migration-identity"
      image                 = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
      workload_profile_name = "Consumption"
    }
  }

  override_resource {
    target          = azurerm_user_assigned_identity.migration[0]
    override_during = plan
    values = {
      id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.ManagedIdentity/userAssignedIdentities/billing-migration"
      principal_id = "00000000-0000-0000-0000-000000000002"
      client_id    = "00000000-0000-0000-0000-000000000003"
    }
  }

  assert {
    condition = (
      azurerm_user_assigned_identity.migration[0].name != azurerm_user_assigned_identity.api.name &&
      azurerm_user_assigned_identity.migration[0].resource_group_name == local.billing_resource_group_name &&
      azurerm_container_app_job.migration[0].resource_group_name == local.billing_resource_group_name &&
      azurerm_user_assigned_identity.migration[0].id != azurerm_user_assigned_identity.api.id &&
      azurerm_user_assigned_identity.migration[0].principal_id != azurerm_user_assigned_identity.api.principal_id &&
      azurerm_role_assignment.migration_registry_secret[0].scope == "${var.development_registry.key_vault_id}/secrets/ghcr-password" &&
      azurerm_role_assignment.migration_registry_secret[0].role_definition_name == "Key Vault Secrets User" &&
      azurerm_role_assignment.migration_registry_secret[0].principal_id == azurerm_user_assigned_identity.migration[0].principal_id &&
      contains(azurerm_container_app_job.migration[0].identity[0].identity_ids, azurerm_user_assigned_identity.migration[0].id) &&
      azurerm_container_app_job.migration[0].registry[0].server == "ghcr.io" &&
      azurerm_container_app_job.migration[0].registry[0].username == var.development_registry.username &&
      azurerm_container_app_job.migration[0].registry[0].password_secret_name == "registry-password" &&
      one(azurerm_container_app_job.migration[0].secret).name == "registry-password" &&
      one(azurerm_container_app_job.migration[0].secret).identity == azurerm_user_assigned_identity.migration[0].id &&
      one(azurerm_container_app_job.migration[0].secret).key_vault_secret_id == "https://example.vault.azure.net/secrets/ghcr-password/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    )
    error_message = "The migration job must use its own identity and a versioned, secret-scoped GHCR credential."
  }

  assert {
    condition = (
      azurerm_container_app_job.migration[0].manual_trigger_config[0].parallelism == 1 &&
      azurerm_container_app_job.migration[0].workload_profile_name == "Consumption" &&
      azurerm_container_app_job.migration[0].manual_trigger_config[0].replica_completion_count == 1 &&
      azurerm_container_app_job.migration[0].replica_retry_limit == 0 &&
      azurerm_container_app_job.migration[0].replica_timeout_in_seconds == 1800 &&
      length(azurerm_container_app_job.migration[0].template[0].container) == 1 &&
      azurerm_container_app_job.migration[0].template[0].container[0].name == "migrate" &&
      azurerm_container_app_job.migration[0].template[0].container[0].image == var.migration_job.image &&
      try(length(azurerm_container_app_job.migration[0].template[0].container[0].command), 0) == 0 &&
      try(length(azurerm_container_app_job.migration[0].template[0].container[0].args), 0) == 0 &&
      length(azurerm_container_app_job.migration[0].template[0].init_container) == 0
    )
    error_message = "The migration job must run one immutable image manually, without retries or command overrides."
  }

  assert {
    condition = (
      azurerm_container_app_job.migration[0].template[0].container[0].env[0].name == "BILLING_MIGRATIONS_CONNECTION" &&
      strcontains(azurerm_container_app_job.migration[0].template[0].container[0].env[0].value, "Server=tcp:example.database.windows.net,1433;Database=Billing;") &&
      strcontains(azurerm_container_app_job.migration[0].template[0].container[0].env[0].value, "Authentication=Active Directory Managed Identity;") &&
      strcontains(azurerm_container_app_job.migration[0].template[0].container[0].env[0].value, "User Id=${azurerm_user_assigned_identity.migration[0].client_id};") &&
      strcontains(azurerm_container_app_job.migration[0].template[0].container[0].env[0].value, "Encrypt=True;TrustServerCertificate=False")
    )
    error_message = "The migration job must use the Billing database, managed identity, and encrypted SQL connection."
  }
}

run "migration_starter_is_job_scoped" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
    migration_starter = {
      identity_name      = "billing-gh-migration-starter"
      credential_name    = "github-development-migration"
      subject            = "repo:Example@123/Billing@456:environment:development-migration"
      role_name          = "Billing Development Migration Starter"
      role_definition_id = "11111111-1111-1111-1111-111111111111"
      role_assignment_id = "22222222-2222-2222-2222-222222222222"
    }
  }

  override_resource {
    target          = azurerm_container_app_job.migration[0]
    override_during = plan
    values = {
      id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.App/jobs/billing-migrate"
    }
  }

  assert {
    condition = (
      azurerm_user_assigned_identity.migration_starter[0].name == var.migration_starter.identity_name &&
      azurerm_federated_identity_credential.migration_starter[0].subject == var.migration_starter.subject &&
      azurerm_federated_identity_credential.migration_starter[0].issuer == "https://token.actions.githubusercontent.com" &&
      toset(azurerm_federated_identity_credential.migration_starter[0].audience) == toset(["api://AzureADTokenExchange"]) &&
      azurerm_role_definition.migration_starter[0].scope == local.migration_starter_scope &&
      toset(azurerm_role_definition.migration_starter[0].assignable_scopes) == toset([local.migration_starter_scope]) &&
      toset(azurerm_role_definition.migration_starter[0].permissions[0].actions) == toset([
        "Microsoft.App/jobs/read",
        "Microsoft.App/jobs/executions/read",
        "Microsoft.App/jobs/execution/read",
        "Microsoft.App/jobs/start/action",
      ]) &&
      azurerm_role_assignment.migration_starter[0].scope == azurerm_container_app_job.migration[0].id &&
      azurerm_role_assignment.migration_starter[0].principal_id == azurerm_user_assigned_identity.migration_starter[0].principal_id
    )
    error_message = "The starter must use exact GitHub federation and only the job-scoped starter role."
  }
}

run "migration_starter_requires_job" {
  command = plan
  variables {
    migration_starter = {
      identity_name      = "billing-gh-migration-starter"
      credential_name    = "github-development-migration"
      subject            = "repo:example/billing:environment:development-migration"
      role_name          = "Billing Development Migration Starter"
      role_definition_id = "11111111-1111-1111-1111-111111111111"
      role_assignment_id = "22222222-2222-2222-2222-222222222222"
    }
  }
  expect_failures = [var.migration_starter]
}

run "migration_starter_rejects_foreign_subject" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
    migration_starter = {
      identity_name      = "billing-gh-migration-starter"
      credential_name    = "github-development-migration"
      subject            = "repo:other/billing:environment:development-migration"
      role_name          = "Billing Development Migration Starter"
      role_definition_id = "11111111-1111-1111-1111-111111111111"
      role_assignment_id = "22222222-2222-2222-2222-222222222222"
    }
  }
  expect_failures = [var.migration_starter]
}

run "migration_starter_rejects_null_fields" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
    migration_starter = {
      identity_name      = null
      credential_name    = "github-development-migration"
      subject            = "repo:example/billing:environment:development-migration"
      role_name          = "Billing Development Migration Starter"
      role_definition_id = "11111111-1111-1111-1111-111111111111"
      role_assignment_id = "22222222-2222-2222-2222-222222222222"
    }
  }
  expect_failures = [var.migration_starter]
}

run "migration_starter_rejects_wrong_environment_case" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
    migration_starter = {
      identity_name      = "billing-gh-migration-starter"
      credential_name    = "github-development-migration"
      subject            = "repo:example/billing:environment:DEVELOPMENT-MIGRATION"
      role_name          = "Billing Development Migration Starter"
      role_definition_id = "11111111-1111-1111-1111-111111111111"
      role_assignment_id = "22222222-2222-2222-2222-222222222222"
    }
  }
  expect_failures = [var.migration_starter]
}

run "reject_invalid_migration_workload_profile" {
  command = plan
  variables {
    migration_job = {
      name                  = "billing-migrate"
      identity_name         = "billing-migration-identity"
      image                 = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
      workload_profile_name = " Consumption "
    }
  }
  expect_failures = [var.migration_job]
}

run "reject_mutable_migration_image" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate:latest"
    }
  }
  expect_failures = [var.migration_job]
}

run "reject_other_migration_registry" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/other/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [var.migration_job]
}

run "reject_shared_migration_identity" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-api-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [var.migration_job]
}

run "reject_unsafe_migration_database_name" {
  command = plan
  variables {
    database_name = "Billing;Encrypt=False"
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [azurerm_container_app_job.migration]
}

run "reject_invalid_migration_server_id" {
  command = plan
  variables {
    sql_server_id = "/subscriptions/example/resourceGroups/example/providers/Microsoft.Sql/servers/example;bad"
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/example/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [azurerm_container_app_job.migration]
}

run "reject_mutable_image" {
  command = plan
  variables {
    app_image = "ghcr.io/example/billing-api:latest"
  }
  expect_failures = [var.app_image]
}

run "reject_other_registry" {
  command = plan
  variables {
    app_image = "ghcr.io/other/billing-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  }
  expect_failures = [var.app_image]
}

run "allow_another_ghcr_owner" {
  command = plan
  variables {
    ghcr_owner = "another-owner"
    app_image  = "ghcr.io/another-owner/billing-api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "ghcr.io/another-owner/billing-migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
}

run "reject_invalid_ghcr_owner" {
  command = plan
  variables {
    ghcr_owner = "invalid/owner"
  }
  expect_failures = [var.ghcr_owner]
}

run "reject_unversioned_registry_secret" {
  command = plan
  variables {
    development_registry = {
      username                = "example"
      key_vault_id            = "/subscriptions/example/resourceGroups/example/providers/Microsoft.KeyVault/vaults/example"
      password_secret_name    = "ghcr-password"
      password_secret_version = ""
    }
  }
  expect_failures = [var.development_registry]
}

run "reject_invalid_registry_vault" {
  command = plan
  variables {
    development_registry = {
      username                = "example"
      key_vault_id            = "/subscriptions/example/resourceGroups/example/providers/Microsoft.KeyVault/vaults/example/extra"
      password_secret_name    = "ghcr-password"
      password_secret_version = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    }
  }
  expect_failures = [var.development_registry]
}

run "reject_empty_registry_username" {
  command = plan
  variables {
    development_registry = {
      username                = " "
      key_vault_id            = "/subscriptions/example/resourceGroups/example/providers/Microsoft.KeyVault/vaults/example"
      password_secret_name    = "ghcr-password"
      password_secret_version = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    }
  }
  expect_failures = [var.development_registry]
}

run "reject_identity_database" {
  command = plan
  variables {
    database_name = "identity"
  }
  expect_failures = [var.database_name]
}

run "reject_database_whitespace" {
  command = plan
  variables {
    database_name = " Billing "
  }
  expect_failures = [var.database_name]
}

run "require_explicit_database_sku" {
  command = plan
  variables {
    database_sku = ""
  }
  expect_failures = [var.database_sku]
}

run "legacy_managed_database" {
  command   = apply
  state_key = "database-state-move"

  module {
    source = "./tests/fixtures/legacy_database"
  }
}

run "default_preserves_managed_database" {
  command   = plan
  state_key = "database-state-move"

  assert {
    condition     = azurerm_mssql_database.billing[0].id == run.legacy_managed_database.database_id
    error_message = "The existing Billing database must retain its state identity when the free tier is disabled."
  }
}
