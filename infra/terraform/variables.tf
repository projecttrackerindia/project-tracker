# ---------- Required ----------
variable "project_id" {
  description = "Google Cloud project ID."
  type        = string
}

variable "domain" {
  description = "Domain the app is served on, e.g. app.projecttracker.in. Point its A record at the output ip_address."
  type        = string
}

variable "smtp_host" {
  description = "SMTP server for sign-in codes and reports (e.g. Amazon SES in an India region, Zoho ZeptoMail). Set up SPF, DKIM and DMARC for the sending domain."
  type        = string
}

variable "smtp_user" {
  type = string
}

variable "smtp_password" {
  type      = string
  sensitive = true
}

variable "email_from" {
  description = "From address, e.g. \"Project Tracker <no-reply@projecttracker.in>\"."
  type        = string
}

# ---------- Domains ----------
variable "site_domain" {
  description = "Domain for the public website, e.g. projecttracker.in (www. is added too). Empty: no website."
  type        = string
  default     = ""
}

variable "api_domain" {
  description = "Optional separate host for the API, e.g. api.projecttracker.in. The app never needs it (it calls /api on its own domain); it is only for integrations."
  type        = string
  default     = ""
}

# ---------- Location ----------
variable "region" {
  description = "Region for everything. Must be an India region so data stays in India."
  type        = string
  default     = "asia-south1"
  validation {
    condition     = contains(["asia-south1", "asia-south2"], var.region)
    error_message = "Use an India region (asia-south1 or asia-south2) so data stays in India."
  }
}

# ---------- Images ----------
variable "image_tag" {
  description = "Image tag used when the services are first created (CI deploys later images itself)."
  type        = string
  default     = "latest"
}

variable "github_repository" {
  description = "owner/repo allowed to deploy (keyless, from its \"production\" environment only)."
  type        = string
  default     = "projecttrackerindia/project-tracker"
}

# ---------- API sizing ----------
variable "api_min_instances" {
  description = "Instances kept running. 1 means no cold starts and background jobs (weekly report, reminders) always run."
  type        = number
  default     = 1
  validation {
    condition     = var.api_min_instances >= 1
    error_message = "Keep at least one API instance: background jobs and reminders run inside it."
  }
}

variable "api_max_instances" {
  description = "Keep 1 until Redis is on and background jobs run as Cloud Run Jobs (docs/ROADMAP.md)."
  type        = number
  default     = 1
}

variable "api_cpu" {
  type    = string
  default = "1"
}

variable "api_memory" {
  type    = string
  default = "1Gi"
}

variable "api_concurrency" {
  description = "Requests (including open live chat connections) one API instance handles at once."
  type        = number
  default     = 250
}

variable "app_min_instances" {
  description = "Web app instances kept warm (1 avoids a cold start on the first visit of the day)."
  type        = number
  default     = 1
}

variable "site_min_instances" {
  description = "Website instances kept warm. 0 is fine: the edge cache serves most visits."
  type        = number
  default     = 0
}

# ---------- Database ----------
variable "db_tier" {
  description = "Cloud SQL machine type. db-custom-1-3840 (1 vCPU, 3.75 GB) suits up to a few hundred people."
  type        = string
  default     = "db-custom-1-3840"
}

variable "db_disk_gb" {
  description = "Starting disk size; it grows automatically."
  type        = number
  default     = 10
}

variable "db_high_availability" {
  description = "Standby database in a second zone with automatic failover (about twice the database cost)."
  type        = bool
  default     = false
}

variable "db_backup_retention_days" {
  description = "Daily backups to keep (point-in-time recovery covers the last 7 days)."
  type        = number
  default     = 14
}

variable "redis_enabled" {
  description = "Memorystore Redis so live chat works across several API instances. Not needed for one instance."
  type        = bool
  default     = false
}

# ---------- Encryption ----------
variable "kms_protection_level" {
  description = "SOFTWARE or HSM. HSM keeps the key in a FIPS 140-2 Level 3 hardware module."
  type        = string
  default     = "HSM"
  validation {
    condition     = contains(["SOFTWARE", "HSM"], var.kms_protection_level)
    error_message = "kms_protection_level must be SOFTWARE or HSM."
  }
}

# ---------- Email and WhatsApp ----------
variable "smtp_port" {
  type    = number
  default = 587
}

variable "whatsapp_phone_number_id" {
  description = "WhatsApp Business Cloud API phone number ID. Empty turns WhatsApp reminders off."
  type        = string
  default     = ""
}

variable "whatsapp_access_token" {
  type      = string
  sensitive = true
  default   = ""
}

# ---------- Edge protection ----------
variable "armor_requests_per_minute" {
  description = "Requests a minute one IP address may make before getting 429s. Offices share an IP, so keep it generous."
  type        = number
  default     = 1500
}

variable "armor_enforce_owasp" {
  description = "false: OWASP rules only log what they would block (start here). true: they block."
  type        = bool
  default     = false
}

# ---------- Monitoring ----------
variable "alert_email" {
  description = "Where uptime, error, database and budget alerts go."
  type        = string
  default     = "support@projecttracker.in"
}

variable "alert_5xx_per_5min" {
  type    = number
  default = 5
}

variable "alert_p95_latency_seconds" {
  type    = number
  default = 2
}

variable "log_retention_days" {
  description = "How long logs are kept (30 to 3650 days; over 30 costs extra)."
  type        = number
  default     = 30
}

variable "billing_account" {
  description = "Billing account ID (XXXXXX-XXXXXX-XXXXXX) for the budget alert. Empty: no budget."
  type        = string
  default     = ""
}

variable "monthly_budget" {
  description = "Monthly budget in budget_currency."
  type        = number
  default     = 20000
}

variable "budget_currency" {
  description = "Must match the billing account's currency."
  type        = string
  default     = "INR"
}

variable "google_client_id" {
  type        = string
  default     = ""
  description = "OAuth client for one-tap Google Meet calls (docs/GO-LIVE.md, step 4b). Empty: people paste a Meet link instead."
}

variable "google_client_secret" {
  type      = string
  default   = ""
  sensitive = true
}
