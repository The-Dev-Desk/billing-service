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
  resource_group_name          = "example"
  location                     = "westus3"
  container_app_environment_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.App/managedEnvironments/shared"
  container_registry_id        = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.ContainerRegistry/registries/example"
  container_registry_server    = "example.azurecr.io"
  app_image                    = "example.azurecr.io/billing/api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  api_name                     = "billing-api"
  identity_name                = "billing-api-identity"
  sql_server_id                = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.Sql/servers/example"
  database_sku                 = "GP_S_Gen5_2"
}

run "foundation_is_internal_and_disabled" {
  command = plan

  assert {
    condition = (
      azurerm_mssql_database.billing.name == "Billing" &&
      azurerm_mssql_database.billing.server_id == var.sql_server_id &&
      azurerm_mssql_database.billing.sku_name == var.database_sku &&
      azurerm_role_assignment.registry_pull.scope == var.container_registry_id &&
      azurerm_role_assignment.registry_pull.role_definition_name == "AcrPull" &&
      azurerm_role_assignment.registry_pull.principal_id == azurerm_user_assigned_identity.api.principal_id &&
      contains(azurerm_container_app.api.identity[0].identity_ids, azurerm_user_assigned_identity.api.id) &&
      azurerm_container_app.api.registry[0].identity == azurerm_user_assigned_identity.api.id &&
      azurerm_container_app.api.registry[0].server == var.container_registry_server
    )
    error_message = "The foundation must use a separate Billing database and a registry-scoped pull role."
  }

  assert {
    condition = (
      !azurerm_container_app.api.ingress[0].external_enabled &&
      !azurerm_container_app.api.ingress[0].allow_insecure_connections &&
      azurerm_container_app.api.ingress[0].target_port == 8080 &&
      azurerm_container_app.api.template[0].min_replicas == 0 &&
      azurerm_container_app.api.template[0].max_replicas == 1 &&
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

run "migration_job_is_manual_and_separate" {
  command = plan
  variables {
    migration_job = {
      name          = "billing-migrate"
      identity_name = "billing-migration-identity"
      image         = "example.azurecr.io/billing/migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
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
      azurerm_user_assigned_identity.migration[0].id != azurerm_user_assigned_identity.api.id &&
      azurerm_user_assigned_identity.migration[0].principal_id != azurerm_user_assigned_identity.api.principal_id &&
      azurerm_role_assignment.migration_registry_pull[0].scope == var.container_registry_id &&
      azurerm_role_assignment.migration_registry_pull[0].role_definition_name == "AcrPull" &&
      azurerm_role_assignment.migration_registry_pull[0].principal_id == azurerm_user_assigned_identity.migration[0].principal_id &&
      contains(azurerm_container_app_job.migration[0].identity[0].identity_ids, azurerm_user_assigned_identity.migration[0].id) &&
      azurerm_container_app_job.migration[0].registry[0].identity == azurerm_user_assigned_identity.migration[0].id &&
      azurerm_container_app_job.migration[0].registry[0].server == var.container_registry_server
    )
    error_message = "The migration job must use its own identity and a registry-scoped pull role."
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
      image         = "example.azurecr.io/billing/migrate:latest"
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
      image         = "other.azurecr.io/billing/migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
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
      image         = "example.azurecr.io/billing/migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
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
      image         = "example.azurecr.io/billing/migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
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
      image         = "example.azurecr.io/billing/migrate@sha256:2222222222222222222222222222222222222222222222222222222222222222"
    }
  }
  expect_failures = [azurerm_container_app_job.migration]
}

run "reject_mutable_image" {
  command = plan
  variables {
    app_image = "example.azurecr.io/billing/api:latest"
  }
  expect_failures = [var.app_image]
}

run "reject_other_registry" {
  command = plan
  variables {
    app_image = "other.azurecr.io/billing/api@sha256:1111111111111111111111111111111111111111111111111111111111111111"
  }
  expect_failures = [var.app_image]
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
