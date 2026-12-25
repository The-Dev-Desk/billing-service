locals {
  migration_starter_scope   = "/subscriptions/${var.subscription_id}/resourceGroups/${local.billing_resource_group_name}"
  migration_starter_enabled = var.migration_starter != null && var.migration_job != null
}

resource "azurerm_user_assigned_identity" "migration_starter" {
  count = local.migration_starter_enabled ? 1 : 0

  name                = var.migration_starter.identity_name
  resource_group_name = local.billing_identity_resource_group_name
  location            = var.location

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_federated_identity_credential" "migration_starter" {
  count = local.migration_starter_enabled ? 1 : 0

  name                      = var.migration_starter.credential_name
  user_assigned_identity_id = azurerm_user_assigned_identity.migration_starter[0].id
  audience                  = ["api://AzureADTokenExchange"]
  issuer                    = "https://token.actions.githubusercontent.com"
  subject                   = var.migration_starter.subject

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_role_definition" "migration_starter" {
  count = local.migration_starter_enabled ? 1 : 0

  name               = var.migration_starter.role_name
  role_definition_id = var.migration_starter.role_definition_id
  scope              = local.migration_starter_scope
  description        = "Allows reviewed Billing development migration job reads and starts, including sensitive execution overrides."
  assignable_scopes  = [local.migration_starter_scope]

  permissions {
    actions = [
      "Microsoft.App/jobs/read",
      "Microsoft.App/jobs/executions/read",
      "Microsoft.App/jobs/execution/read",
      "Microsoft.App/jobs/start/action",
    ]
  }

  lifecycle {
    prevent_destroy = true
  }
}

resource "azurerm_role_assignment" "migration_starter" {
  count = local.migration_starter_enabled ? 1 : 0

  name               = var.migration_starter.role_assignment_id
  scope              = azurerm_container_app_job.migration[0].id
  role_definition_id = azurerm_role_definition.migration_starter[0].role_definition_resource_id
  principal_id       = azurerm_user_assigned_identity.migration_starter[0].principal_id

  # Temporarily permit the reviewed development job rename. Restore
  # prevent_destroy on this assignment immediately after the transition.
}
