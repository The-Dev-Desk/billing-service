output "database_id" {
  description = "Resource ID of the separate Billing database."
  value       = azurerm_mssql_database.billing.id
}

output "api_identity_principal_id" {
  description = "Principal ID of the Billing API managed identity."
  value       = azurerm_user_assigned_identity.api.principal_id
}

output "api_id" {
  description = "Resource ID of the internal Billing Container App."
  value       = azurerm_container_app.api.id
}
