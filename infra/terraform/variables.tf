variable "project_id" {
  description = "Google Cloud project ID."
  type        = string
}

variable "region" {
  description = "Region for everything. asia-south1 is Mumbai, so data stays in India."
  type        = string
  default     = "asia-south1"
}

variable "domain" {
  description = "Domain the app is served on, e.g. app.yourcompany.in. Point its A record at the output ip_address."
  type        = string
}

variable "site_domain" {
  description = "Optional. Domain for the public website, e.g. yourcompany.in (www. is added too). Leave empty to skip the website."
  type        = string
  default     = ""
}

variable "image_tag" {
  description = "Container image tag to deploy (CI uses the git commit SHA)."
  type        = string
  default     = "latest"
}

variable "db_tier" {
  description = "Cloud SQL machine type. db-custom-1-3840 suits up to a few hundred users."
  type        = string
  default     = "db-custom-1-3840"
}

variable "db_high_availability" {
  description = "Standby database in a second Mumbai zone (about twice the database cost)."
  type        = bool
  default     = false
}

variable "kms_protection_level" {
  description = "SOFTWARE or HSM. HSM keeps the key in a FIPS 140-2 Level 3 hardware module."
  type        = string
  default     = "HSM"
}

variable "smtp_host" {
  description = "SMTP server for sign-in codes and reports (e.g. Amazon SES Mumbai, Zoho, SendGrid). Set up SPF, DKIM and DMARC for the sending domain."
  type        = string
}

variable "smtp_port" {
  type    = number
  default = 587
}

variable "smtp_user" {
  type = string
}

variable "smtp_password" {
  type      = string
  sensitive = true
}

variable "email_from" {
  description = "From address, e.g. \"Project Tracker <no-reply@yourcompany.in>\"."
  type        = string
}

variable "whatsapp_phone_number_id" {
  description = "WhatsApp Business Cloud API phone number ID. Leave empty to turn WhatsApp reminders off."
  type        = string
  default     = ""
}

variable "whatsapp_access_token" {
  type      = string
  sensitive = true
  default   = ""
}

variable "alert_email" {
  description = "Where uptime and error alerts go."
  type        = string
}
