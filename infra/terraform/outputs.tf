output "database_id" {
  description = "Resource ID of the separate Billing database."
  value       = local.billing_database_id
}

output "migration_identity_principal_id" {
  description = "Principal ID of the optional migration managed identity; SQL permissions are provisioned separately."
  value       = try(azurerm_user_assigned_identity.migration[0].principal_id, null)
}

output "migration_job_id" {
  description = "Resource ID of the optional manual migration job."
  value       = try(azurerm_container_app_job.migration[0].id, null)
}

output "api_identity_principal_id" {
  description = "Principal ID of the Billing API managed identity."
  value       = azurerm_user_assigned_identity.api.principal_id
}

output "api_id" {
  description = "Resource ID of the internal Billing Container App."
  value       = try(azurerm_container_app.api[0].id, null)
}

output "api_ingress_fqdn" {
  description = "FQDN reported by the internal Billing Container App ingress."
  value       = try(azurerm_container_app.api[0].ingress[0].fqdn, null)
}
