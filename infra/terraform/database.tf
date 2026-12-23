resource "azurerm_mssql_database" "billing" {
  count = var.database_free_tier ? 0 : 1

  name                        = var.database_name
  server_id                   = var.sql_server_id
  sku_name                    = var.database_sku
  auto_pause_delay_in_minutes = var.database_billable_serverless ? 15 : null
  min_capacity                = var.database_billable_serverless ? 0.5 : null
  max_size_gb                 = var.database_billable_serverless ? 32 : null
  storage_account_type        = var.database_billable_serverless ? "Local" : null

  lifecycle {
    prevent_destroy = true
  }
}

moved {
  from = azurerm_mssql_database.billing
  to   = azurerm_mssql_database.billing[0]
}

resource "azapi_resource" "free_billing_database" {
  count     = var.database_free_tier ? 1 : 0
  type      = "Microsoft.Sql/servers/databases@2025-01-01"
  parent_id = var.sql_server_id
  name      = var.database_name
  location  = var.location

  # Azure accepts fractional serverless vCores although the schema uses integers.
  schema_validation_enabled = false
  response_export_values    = []
  body = {
    sku = {
      name     = "GP_S_Gen5"
      tier     = "GeneralPurpose"
      family   = "Gen5"
      capacity = 2
    }
    properties = {
      autoPauseDelay                   = 15
      minCapacity                      = 0.5
      maxSizeBytes                     = 34359738368
      requestedBackupStorageRedundancy = "Local"
      useFreeLimit                     = true
      freeLimitExhaustionBehavior      = "AutoPause"
    }
  }

  lifecycle {
    prevent_destroy = true
  }
}

locals {
  billing_database_id   = var.database_free_tier ? azapi_resource.free_billing_database[0].id : azurerm_mssql_database.billing[0].id
  billing_database_name = var.database_free_tier ? azapi_resource.free_billing_database[0].name : azurerm_mssql_database.billing[0].name
}
