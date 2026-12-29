# ---------------- Database (Cloud SQL, PostgreSQL 16, private IP only) ----------------
resource "google_sql_database_instance" "main" {
  name                = "project-tracker-db"
  database_version    = "POSTGRES_16"
  region              = var.region
  deletion_protection = true

  settings {
    tier                        = var.db_tier
    edition                     = "ENTERPRISE"
    availability_type           = var.db_high_availability ? "REGIONAL" : "ZONAL"
    disk_type                   = "PD_SSD"
    disk_size                   = var.db_disk_gb
    disk_autoresize             = true
    deletion_protection_enabled = true # also blocks deletion from the console and gcloud
    user_labels                 = local.labels

    backup_configuration {
      enabled                        = true
      start_time                     = "21:30"    # UTC, i.e. 3:00 AM in India
      location                       = var.region # backups stay in India
      point_in_time_recovery_enabled = true
      transaction_log_retention_days = 7
      backup_retention_settings {
        retained_backups = var.db_backup_retention_days
        retention_unit   = "COUNT"
      }
    }

    ip_configuration {
      ipv4_enabled                                  = false # no public address at all
      private_network                               = google_compute_network.main.id
      enable_private_path_for_google_cloud_services = true
      ssl_mode                                      = "ENCRYPTED_ONLY"
    }

    maintenance_window {
      day          = 7  # Sunday
      hour         = 21 # UTC, i.e. 2:30 AM Monday in India
      update_track = "stable"
    }

    insights_config {
      query_insights_enabled  = true
      record_application_tags = false
      record_client_address   = false
    }
    database_flags {
      name  = "log_min_duration_statement"
      value = "1000" # log queries slower than 1 s (statement text only, never parameter values)
    }
    database_flags {
      name  = "log_parameter_max_length" # keep query parameters (people's data) out of the logs
      value = "0"
    }
  }

  lifecycle { prevent_destroy = true }
  depends_on = [google_project_service.apis, google_service_networking_connection.private_services]
}

resource "google_sql_database" "main" {
  name     = local.db_name
  instance = google_sql_database_instance.main.name
}

resource "google_sql_user" "api" {
  name     = "pt_api"
  instance = google_sql_database_instance.main.name
  password = random_password.db.result
}

# ---------------- Optional: Redis for live chat across several API instances ----------------
# Off by default: one API instance handles a few thousand people. Turn it on (redis_enabled = true)
# before raising api_max_instances above 1.
resource "google_redis_instance" "backplane" {
  count                   = var.redis_enabled ? 1 : 0
  name                    = "pt-signalr"
  tier                    = "BASIC"
  memory_size_gb          = 1
  region                  = var.region
  redis_version           = "REDIS_7_2"
  authorized_network      = google_compute_network.main.id
  connect_mode            = "PRIVATE_SERVICE_ACCESS"
  auth_enabled            = true
  transit_encryption_mode = "DISABLED" # private VPC only; see docs/RUNBOOK.md before enabling TLS
  labels                  = local.labels
  depends_on              = [google_service_networking_connection.private_services]
}
