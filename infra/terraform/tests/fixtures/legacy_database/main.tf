terraform {
  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
  }
}

resource "azurerm_mssql_database" "billing" {
  name      = "Billing"
  server_id = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/example/providers/Microsoft.Sql/servers/example"
  sku_name  = "GP_S_Gen5_2"

  lifecycle {
    prevent_destroy = true
  }
}

output "database_id" {
  value = azurerm_mssql_database.billing.id
}
