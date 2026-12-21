resource "azurerm_user_assigned_identity" "api" {
  name                = var.identity_name
  resource_group_name = var.resource_group_name
  location            = var.location
}

resource "azurerm_role_assignment" "registry_pull" {
  scope                = var.container_registry_id
  role_definition_name = "AcrPull"
  principal_id         = azurerm_user_assigned_identity.api.principal_id
}

resource "azurerm_container_app" "api" {
  name                         = var.api_name
  resource_group_name          = var.resource_group_name
  container_app_environment_id = var.container_app_environment_id
  revision_mode                = "Single"

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.api.id]
  }

  registry {
    server   = var.container_registry_server
    identity = azurerm_user_assigned_identity.api.id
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
      cpu    = 0.25
      memory = "0.5Gi"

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

  depends_on = [azurerm_role_assignment.registry_pull]
}
