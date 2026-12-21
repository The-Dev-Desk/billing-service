variable "subscription_id" {
  description = "Azure subscription containing the Billing resources."
  type        = string
}

variable "resource_group_name" {
  description = "Existing resource group for the Billing app and identity."
  type        = string
}

variable "location" {
  description = "Azure region for the Billing managed identity."
  type        = string
}

variable "container_app_environment_id" {
  description = "Existing Container Apps environment with reviewed network and diagnostic configuration."
  type        = string
}

variable "container_registry_id" {
  description = "Existing Azure Container Registry resource ID using registry-level RBAC."
  type        = string
}

variable "container_registry_server" {
  description = "Login server of the same Azure Container Registry."
  type        = string

  validation {
    condition     = can(regex("^[a-z0-9][a-z0-9.-]*$", var.container_registry_server))
    error_message = "The registry server must be a lowercase hostname without a scheme or path."
  }
}

variable "app_image" {
  description = "Billing API image in the configured registry, pinned by SHA-256 digest."
  type        = string

  validation {
    condition = can(regex("^[a-z0-9.-]+(/[a-z0-9._-]+)+@sha256:[a-f0-9]{64}$", var.app_image)) && startswith(
      var.app_image, "${var.container_registry_server}/"
    )
    error_message = "The API image must be in the configured registry and pinned by a lowercase SHA-256 digest."
  }
}

variable "api_name" {
  description = "Name of the internal Billing Container App."
  type        = string
}

variable "identity_name" {
  description = "Name of the Billing API user-assigned managed identity."
  type        = string
}

variable "sql_server_id" {
  description = "Existing SQL server resource ID with reviewed networking and Entra-only authentication."
  type        = string
}

variable "database_name" {
  description = "Name of the separate Billing database; do not use an existing Identity database name."
  type        = string
  default     = "Billing"

  validation {
    condition     = length(trimspace(var.database_name)) > 0 && lower(trimspace(var.database_name)) != "identity" && var.database_name == trimspace(var.database_name)
    error_message = "Use a nonempty Billing database name without surrounding whitespace, not Identity."
  }
}

variable "database_sku" {
  description = "Explicit Azure SQL database SKU selected after reviewing pricing and availability."
  type        = string

  validation {
    condition     = length(trimspace(var.database_sku)) > 0 && var.database_sku == trimspace(var.database_sku)
    error_message = "An explicit database SKU without surrounding whitespace is required."
  }
}
