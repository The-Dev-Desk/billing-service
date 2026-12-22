mock_provider "azurerm" {
  mock_resource "azurerm_user_assigned_identity" {
    override_during = plan
    defaults = {
      id           = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.ManagedIdentity/userAssignedIdentities/billing-api"
      principal_id = "00000000-0000-0000-0000-000000000001"
    }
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
      azurerm_mssql_database.billing.name == "Billing" &&
      azurerm_mssql_database.billing.server_id == var.sql_server_id &&
      azurerm_mssql_database.billing.sku_name == var.database_sku &&
      azurerm_role_assignment.registry_secret.scope == "${var.development_registry.key_vault_id}/secrets/ghcr-password" &&
      azurerm_role_assignment.registry_secret.role_definition_name == "Key Vault Secrets User" &&
      azurerm_role_assignment.registry_secret.principal_id == azurerm_user_assigned_identity.api.principal_id &&
      contains(azurerm_container_app.api.identity[0].identity_ids, azurerm_user_assigned_identity.api.id) &&
      azurerm_container_app.api.registry[0].server == "ghcr.io" &&
      azurerm_container_app.api.registry[0].username == var.development_registry.username &&
      azurerm_container_app.api.registry[0].password_secret_name == "registry-password" &&
      one(azurerm_container_app.api.secret).name == "registry-password" &&
      one(azurerm_container_app.api.secret).identity == azurerm_user_assigned_identity.api.id &&
      one(azurerm_container_app.api.secret).key_vault_secret_id == "https://example.vault.azure.net/secrets/ghcr-password/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
    )
    error_message = "The foundation must use a separate Billing database and a versioned, secret-scoped GHCR credential."
  }

  assert {
    condition = (
      !azurerm_container_app.api.ingress[0].external_enabled &&
      !azurerm_container_app.api.ingress[0].allow_insecure_connections &&
      azurerm_container_app.api.ingress[0].target_port == 8080 &&
      azurerm_container_app.api.workload_profile_name == null &&
      azurerm_container_app.api.template[0].min_replicas == 0 &&
      azurerm_container_app.api.template[0].max_replicas == 1 &&
      azurerm_container_app.api.template[0].container[0].cpu == 0.25 &&
      azurerm_container_app.api.template[0].container[0].memory == "0.5Gi" &&
      azurerm_container_app.api.template[0].container[0].image == var.app_image &&
      azurerm_container_app.api.template[0].container[0].liveness_probe[0].path == "/health"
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
      } : lookup({ for setting in azurerm_container_app.api.template[0].container[0].env : setting.name => setting.value }, name, null) == value
    ])
    error_message = "The deployed foundation must run in Production with billing and webhook routes disabled."
  }

  assert {
    condition     = length(azurerm_container_app_job.migration) == 0 && length(azurerm_user_assigned_identity.migration) == 0
    error_message = "The migration job and its identity must be disabled by default."
  }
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
      azurerm_container_app.api.resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app.api.container_app_environment_id == var.container_app_environment_id &&
      azurerm_user_assigned_identity.migration[0].resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app_job.migration[0].resource_group_name == one(azurerm_resource_group.billing).name &&
      azurerm_container_app_job.migration[0].container_app_environment_id == var.container_app_environment_id &&
      azurerm_mssql_database.billing.server_id == var.sql_server_id
    )
    error_message = "The opt-in Billing resource group must host the app and identity without moving the shared SQL server."
  }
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
      azurerm_container_app.api.resource_group_name == var.resource_group_name &&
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
      azurerm_container_app.api.template[0].container[0].cpu == 1.25 &&
      azurerm_container_app.api.template[0].container[0].memory == "2.5Gi"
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
    condition     = azurerm_container_app.api.workload_profile_name == "Consumption"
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
      azurerm_container_app.api.template[0].container[0].cpu == 4 &&
      azurerm_container_app.api.template[0].container[0].memory == "8Gi"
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
