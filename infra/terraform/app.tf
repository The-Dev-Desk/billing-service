locals {
  billing_resource_group_name          = var.create_resource_group ? azurerm_resource_group.billing[0].name : var.resource_group_name
  billing_identity_resource_group_name = var.identity_resource_group_name == null ? local.billing_resource_group_name : var.identity_resource_group_name
  registry_secret_scope                = var.development_registry == null ? null : "${var.development_registry.key_vault_id}/secrets/${var.development_registry.password_secret_name}"
  registry_secret_url                  = var.development_registry == null ? null : "https://${lower(element(reverse(split("/", var.development_registry.key_vault_id)), 0))}.vault.azure.net/secrets/${var.development_registry.password_secret_name}/${var.development_registry.password_secret_version}"
}

resource "azurerm_resource_group" "billing" {
  count = var.create_resource_group ? 1 : 0

  name     = var.resource_group_name
  location = var.location

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_user_assigned_identity" "api" {
  name                = var.identity_name
  resource_group_name = local.billing_identity_resource_group_name
  location            = var.location
}

resource "azurerm_role_assignment" "registry_secret" {
  count = var.deploy_api ? 1 : 0

  scope                = local.registry_secret_scope
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.api.principal_id
}

moved {
  from = azurerm_role_assignment.registry_secret
  to   = azurerm_role_assignment.registry_secret[0]
}

resource "azurerm_container_app" "api" {
  count = var.deploy_api ? 1 : 0

  name                         = var.api_name
  resource_group_name          = local.billing_resource_group_name
  container_app_environment_id = var.container_app_environment_id
  revision_mode                = "Single"
  workload_profile_name        = var.api_workload_profile_name

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.api.id]
  }

  registry {
    server               = "ghcr.io"
    username             = var.development_registry.username
    password_secret_name = "registry-password"
  }

  secret {
    name                = "registry-password"
    identity            = azurerm_user_assigned_identity.api.id
    key_vault_secret_id = local.registry_secret_url
  }

  ingress {
    external_enabled           = false
    allow_insecure_connections = false
    target_port                = 8080
    transport                  = "http"

    traffic_weight {
      latest_revision = true
      percentage      = 100
    }
  }

  template {
    min_replicas = 0
    max_replicas = 1

    container {
      name   = "api"
      image  = var.app_image
      cpu    = var.api_cpu
      memory = "${var.api_cpu * 2}Gi"

      dynamic "env" {
        for_each = {
          ASPNETCORE_ENVIRONMENT              = "Production"
          ASPNETCORE_URLS                     = "http://+:8080"
          Billing__Accounts__Enabled          = "false"
          Billing__Webhooks__Enabled          = "false"
          Billing__WebhookProcessing__Enabled = "false"
        }
        content {
          name  = env.key
          value = env.value
        }
      }

      liveness_probe {
        transport        = "HTTP"
        port             = 8080
        path             = "/health"
        initial_delay    = 10
        interval_seconds = 10
        timeout          = 5
      }
    }
  }

  depends_on = [azurerm_role_assignment.registry_secret]
}

moved {
  from = azurerm_container_app.api
  to   = azurerm_container_app.api[0]
}
