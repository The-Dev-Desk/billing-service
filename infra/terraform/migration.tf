resource "azurerm_user_assigned_identity" "migration" {
  count = var.migration_job == null ? 0 : 1

  name                = var.migration_job.identity_name
  resource_group_name = local.billing_identity_resource_group_name
  location            = var.location
}

resource "azurerm_role_assignment" "migration_registry_secret" {
  count = var.migration_job == null ? 0 : 1

  scope                = local.registry_secret_scope
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.migration[0].principal_id
}

resource "azurerm_container_app_job" "migration" {
  count = var.migration_job == null ? 0 : 1

  name                         = var.migration_job.name
  location                     = var.location
  resource_group_name          = local.billing_resource_group_name
  container_app_environment_id = var.container_app_environment_id
  workload_profile_name        = var.migration_job.workload_profile_name
  replica_timeout_in_seconds   = 1800
  replica_retry_limit          = 0

  manual_trigger_config {
    parallelism              = 1
    replica_completion_count = 1
  }

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.migration[0].id]
  }

  registry {
    server               = "ghcr.io"
    username             = var.development_registry.username
    password_secret_name = "registry-password"
  }

  secret {
    name                = "registry-password"
    identity            = azurerm_user_assigned_identity.migration[0].id
    key_vault_secret_id = local.registry_secret_url
  }

  template {
    container {
      name   = "migrate"
      image  = var.migration_job.image
      cpu    = 0.25
      memory = "0.5Gi"

      env {
        name  = "BILLING_MIGRATIONS_CONNECTION"
        value = "Server=tcp:${element(reverse(split("/", var.sql_server_id)), 0)}.database.windows.net,1433;Database=${local.billing_database_name};Authentication=Active Directory Managed Identity;User Id=${azurerm_user_assigned_identity.migration[0].client_id};Encrypt=True;TrustServerCertificate=False"
      }
    }
  }

  lifecycle {
    precondition {
      condition     = can(regex("^/subscriptions/[^/]+/resourcegroups/[^/]+/providers/microsoft[.]sql/servers/[a-z0-9-]+$", lower(var.sql_server_id)))
      error_message = "The migration job requires an Azure SQL server resource ID with a public-cloud server name."
    }

    precondition {
      condition     = can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$", var.database_name))
      error_message = "The migration job requires a simple database name without connection-string delimiters."
    }
  }

  depends_on = [azurerm_role_assignment.migration_registry_secret]
}
