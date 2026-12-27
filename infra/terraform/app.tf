locals {
  billing_resource_group_name          = var.create_resource_group ? azurerm_resource_group.billing[0].name : var.resource_group_name
  billing_identity_resource_group_name = var.identity_resource_group_name == null ? local.billing_resource_group_name : var.identity_resource_group_name
  registry_secret_scope                = var.development_registry == null ? null : "${var.development_registry.key_vault_id}/secrets/${var.development_registry.password_secret_name}"
  registry_secret_url                  = var.development_registry == null ? null : "https://${lower(element(reverse(split("/", var.development_registry.key_vault_id)), 0))}.vault.azure.net/secrets/${var.development_registry.password_secret_name}/${var.development_registry.password_secret_version}"
  vault_url                            = var.development_registry == null ? null : "https://${lower(element(reverse(split("/", var.development_registry.key_vault_id)), 0))}.vault.azure.net"
  development_secrets = var.development_api == null || !var.deploy_api || var.development_registry == null ? {} : merge(
    var.development_api.identity_ca == null ? {} : {
      identity-ca = var.development_api.identity_ca
    },
    var.development_api.stripe_key == null ? {} : {
      stripe-key = var.development_api.stripe_key
    },
    var.development_api.webhook == null ? {} : {
      webhook-signing = {
        name    = var.development_api.webhook.secret_name
        version = var.development_api.webhook.secret_version
      }
    }
  )
  development_environment = var.development_api == null ? {} : merge(
    {
      Billing__Identity__Authority         = var.development_api.identity_authority
      Billing__Identity__Audience          = var.development_api.identity_audience
      Billing__Identity__Origin            = var.development_api.identity_origin
      Billing__Identity__MfaClaimNamespace = var.development_api.mfa_claim_namespace
      Billing__Checkout__Enabled           = tostring(var.development_api.checkout != null)
      Billing__Stripe__LiveMode            = "false"
      ConnectionStrings__Billing           = "Server=tcp:${element(reverse(split("/", var.sql_server_id)), 0)}.database.windows.net,1433;Database=${local.billing_database_name};Authentication=Active Directory Managed Identity;User Id=${azurerm_user_assigned_identity.api.client_id};Encrypt=True;TrustServerCertificate=False"
    },
    var.development_api.identity_ca == null ? {} : {
      Billing__Identity__TrustCaFile     = "/tmp/identity-ca.pem"
      Billing__Identity__TrustCaRevision = sha256(jsonencode(var.development_api.identity_ca))
    },
    { for index, client in var.development_api.allowed_clients : "Billing__Identity__AllowedClients__${index}" => client },
    { for index, address in var.development_api.trusted_proxy_addresses : "Billing__TrustedProxyAddresses__${index}" => address },
    var.development_api.checkout == null ? {} : merge({
      Billing__Checkout__SuccessUrl = var.development_api.checkout.success_url
      Billing__Checkout__CancelUrl  = var.development_api.checkout.cancel_url
      }, {
      for module, price in var.development_api.checkout.prices : "Billing__Checkout__Prices__${module}" => price
    })
  )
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

resource "azurerm_role_assignment" "development_secret" {
  for_each = local.development_secrets

  scope                = "${var.development_registry.key_vault_id}/secrets/${each.value.name}"
  role_definition_name = "Key Vault Secrets User"
  principal_id         = azurerm_user_assigned_identity.api.principal_id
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

  dynamic "secret" {
    for_each = local.development_secrets
    content {
      name                = secret.key
      identity            = azurerm_user_assigned_identity.api.id
      key_vault_secret_id = "${local.vault_url}/secrets/${secret.value.name}/${secret.value.version}"
    }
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
    min_replicas = try(var.development_api.webhook.processing, false) ? 1 : 0
    max_replicas = 1

    dynamic "volume" {
      for_each = contains(keys(local.development_secrets), "identity-ca") ? [1] : []
      content {
        name         = "identity-ca"
        storage_type = "Secret"
      }
    }

    container {
      name   = "api"
      image  = var.app_image
      cpu    = var.api_cpu
      memory = "${var.api_cpu * 2}Gi"

      dynamic "env" {
        for_each = merge({
          ASPNETCORE_ENVIRONMENT              = var.development_api == null ? "Production" : "Development"
          ASPNETCORE_URLS                     = "http://+:8080"
          Billing__Accounts__Enabled          = tostring(var.development_api != null)
          Billing__Webhooks__Enabled          = tostring(try(var.development_api.webhook != null, false))
          Billing__WebhookProcessing__Enabled = tostring(try(var.development_api.webhook.processing, false))
        }, local.development_environment)
        content {
          name  = env.key
          value = env.value
        }
      }

      dynamic "env" {
        for_each = merge(
          contains(keys(local.development_secrets), "stripe-key") ? { Billing__Stripe__SecretKey = "stripe-key" } : {},
          contains(keys(local.development_secrets), "webhook-signing") ? { Billing__Stripe__WebhookSecret = "webhook-signing" } : {}
        )
        content {
          name        = env.key
          secret_name = env.value
        }
      }

      dynamic "volume_mounts" {
        for_each = contains(keys(local.development_secrets), "identity-ca") ? [1] : []
        content {
          name     = "identity-ca"
          path     = "/tmp/identity-ca.pem"
          sub_path = "identity-ca"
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

  lifecycle {
    precondition {
      condition = var.development_api == null ? true : (
        can(regex("^/subscriptions/[^/]+/resourcegroups/[^/]+/providers/microsoft[.]sql/servers/[a-z0-9-]+$", lower(var.sql_server_id))) &&
        can(regex("^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$", var.database_name))
      )
      error_message = "Development API SQL access requires a public-cloud Azure SQL server ID and a simple Billing database name."
    }
  }

  depends_on = [azurerm_role_assignment.registry_secret, azurerm_role_assignment.development_secret]
}

moved {
  from = azurerm_container_app.api
  to   = azurerm_container_app.api[0]
}
