resource "azurerm_mssql_database" "billing" {
  name      = var.database_name
  server_id = var.sql_server_id
  sku_name  = var.database_sku

  lifecycle {
    prevent_destroy = true
  }
}
