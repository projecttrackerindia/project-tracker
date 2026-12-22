# Project Tracker on Google Cloud, India region (Mumbai, asia-south1).
#
#   Browser ──TLS 1.3 + X25519MLKEM768 (post-quantum)──▶ HTTPS load balancer (+ Cloud Armor)
#        /api, /hubs, /health ─▶ Cloud Run "api" ──▶ Cloud SQL PostgreSQL 16 (daily backups, PITR)
#        everything else      ─▶ Cloud Run "app"       └─▶ Cloud KMS key wraps each workspace's data key
#
# Usage: see infra/README.md.

terraform {
  required_version = ">= 1.6"
  required_providers {
    google = { source = "hashicorp/google", version = ">= 7.0" }
    random = { source = "hashicorp/random", version = ">= 3.6" }
  }
}

provider "google" {
  project = var.project_id
  region  = var.region
}

locals {
  services = ["run.googleapis.com", "sqladmin.googleapis.com", "cloudkms.googleapis.com", "secretmanager.googleapis.com",
  "artifactregistry.googleapis.com", "compute.googleapis.com", "monitoring.googleapis.com", "logging.googleapis.com"]
  image_api  = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}/api:${var.image_tag}"
  image_app  = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}/app:${var.image_tag}"
  image_site = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}/site:${var.image_tag}"
  site       = var.site_domain != ""
  db_name    = "project_tracker"
}

resource "google_project_service" "apis" {
  for_each           = toset(local.services)
  service            = each.value
  disable_on_destroy = false
}

resource "google_artifact_registry_repository" "images" {
  location      = var.region
  repository_id = "project-tracker"
  format        = "DOCKER"
  depends_on    = [google_project_service.apis]
}

# ---------------- Encryption keys (Cloud KMS) ----------------
# The KEK never leaves KMS. The API asks KMS to wrap/unwrap each workspace's AES-256 data key.
resource "google_kms_key_ring" "main" {
  name       = "project-tracker"
  location   = var.region
  depends_on = [google_project_service.apis]
}

resource "google_kms_crypto_key" "data" {
  name            = "workspace-data-keys"
  key_ring        = google_kms_key_ring.main.id
  purpose         = "ENCRYPT_DECRYPT"
  rotation_period = "7776000s" # 90 days; old versions stay available to unwrap older keys
  version_template {
    algorithm        = "GOOGLE_SYMMETRIC_ENCRYPTION" # AES-256-GCM: symmetric, so not weakened by quantum computers in practice
    protection_level = var.kms_protection_level
  }
  lifecycle { prevent_destroy = true }
}

# ---------------- Service account for the API ----------------
resource "google_service_account" "api" {
  account_id   = "pt-api"
  display_name = "Project Tracker API"
}

resource "google_kms_crypto_key_iam_member" "api_kms" {
  crypto_key_id = google_kms_crypto_key.data.id
  role          = "roles/cloudkms.cryptoKeyEncrypterDecrypter"
  member        = "serviceAccount:${google_service_account.api.email}"
}

resource "google_project_iam_member" "api_sql" {
  project = var.project_id
  role    = "roles/cloudsql.client"
  member  = "serviceAccount:${google_service_account.api.email}"
}

# ---------------- Database (Cloud SQL, PostgreSQL 16) ----------------
resource "random_password" "db" {
  length  = 40
  special = false
}

resource "google_sql_database_instance" "main" {
  name                = "project-tracker-db"
  database_version    = "POSTGRES_16"
  region              = var.region
  deletion_protection = true

  settings {
    tier              = var.db_tier
    availability_type = var.db_high_availability ? "REGIONAL" : "ZONAL"
    disk_autoresize   = true
    disk_type         = "PD_SSD"

    backup_configuration {
      enabled                        = true
      start_time                     = "21:30"    # UTC = 3:00 AM IST
      location                       = var.region # backups stay in India
      point_in_time_recovery_enabled = true
      transaction_log_retention_days = 7
      backup_retention_settings { retained_backups = 7 }
    }

    ip_configuration {
      ipv4_enabled = true # reachable only through the Cloud SQL connector (IAM + TLS); no authorised networks
      ssl_mode     = "ENCRYPTED_ONLY"
    }

    insights_config { query_insights_enabled = true }
    database_flags {
      name  = "log_min_duration_statement"
      value = "1000"
    }
    maintenance_window {
      day  = 7 # Sunday
      hour = 21
    }
  }
  depends_on = [google_project_service.apis]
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

# ---------------- Secrets ----------------
resource "random_bytes" "jwt" { length = 64 }
resource "random_bytes" "pepper" { length = 32 }

locals {
  secrets = {
    "pt-db-connection"  = "Host=/cloudsql/${google_sql_database_instance.main.connection_name};Database=${local.db_name};Username=${google_sql_user.api.name};Password=${random_password.db.result};SSL Mode=Disable"
    "pt-jwt-key"        = random_bytes.jwt.base64
    "pt-code-pepper"    = random_bytes.pepper.base64
    "pt-smtp-password"  = var.smtp_password == "" ? "unset" : var.smtp_password
    "pt-whatsapp-token" = var.whatsapp_access_token == "" ? "unused" : var.whatsapp_access_token
  }
}

resource "google_secret_manager_secret" "s" {
  for_each  = local.secrets
  secret_id = each.key
  replication {
    user_managed {
      replicas { location = var.region } # secrets stay in India
    }
  }
  depends_on = [google_project_service.apis]
}

resource "google_secret_manager_secret_version" "s" {
  for_each    = local.secrets
  secret      = google_secret_manager_secret.s[each.key].id
  secret_data = each.value
}

resource "google_secret_manager_secret_iam_member" "api" {
  for_each  = local.secrets
  secret_id = google_secret_manager_secret.s[each.key].id
  role      = "roles/secretmanager.secretAccessor"
  member    = "serviceAccount:${google_service_account.api.email}"
}

# ---------------- Cloud Run: API ----------------
resource "google_cloud_run_v2_service" "api" {
  name     = "pt-api"
  location = var.region
  ingress  = "INGRESS_TRAFFIC_INTERNAL_LOAD_BALANCER" # only reachable through the load balancer

  template {
    service_account                  = google_service_account.api.email
    session_affinity                 = true
    timeout                          = "3600s" # live chat connections
    max_instance_request_concurrency = 250
    scaling {
      min_instance_count = 1
      # Background jobs (weekly report, reminders) and live chat assume one instance.
      # Before raising this, set Redis:ConnectionString and move jobs to Cloud Run Jobs (see ROADMAP.md).
      max_instance_count = 1
    }
    volumes {
      name = "cloudsql"
      cloud_sql_instance { instances = [google_sql_database_instance.main.connection_name] }
    }
    containers {
      image = local.image_api
      ports { container_port = 8080 }
      resources {
        limits   = { cpu = "1", memory = "1Gi" }
        cpu_idle = false # keep CPU for background workers between requests
      }
      volume_mounts {
        name       = "cloudsql"
        mount_path = "/cloudsql"
      }
      dynamic "env" {
        for_each = {
          ASPNETCORE_ENVIRONMENT    = "Production"
          App__PublicUrl            = "https://${var.domain}"
          App__AllowedOrigins       = "https://${var.domain}"
          Auth__SecureCookies       = "true"
          Encryption__Provider      = "GcpKms"
          Encryption__GcpKmsKeyName = google_kms_crypto_key.data.id
          Email__Provider           = "Smtp"
          Smtp__Host                = var.smtp_host
          Smtp__Port                = tostring(var.smtp_port)
          Smtp__User                = var.smtp_user
          Smtp__From                = var.email_from
          WhatsApp__Provider        = var.whatsapp_phone_number_id == "" ? "Log" : "CloudApi"
          WhatsApp__PhoneNumberId   = var.whatsapp_phone_number_id
          Database__AutoMigrate     = "true"
        }
        content {
          name  = env.key
          value = env.value
        }
      }
      dynamic "env" {
        for_each = {
          ConnectionStrings__Default = "pt-db-connection"
          Auth__JwtKey               = "pt-jwt-key"
          Auth__CodePepper           = "pt-code-pepper"
          Smtp__Password             = "pt-smtp-password"
          WhatsApp__AccessToken      = "pt-whatsapp-token"
        }
        content {
          name = env.key
          value_source {
            secret_key_ref {
              secret  = google_secret_manager_secret.s[env.value].secret_id
              version = "latest"
            }
          }
        }
      }
      startup_probe {
        http_get { path = "/health" }
        initial_delay_seconds = 5
        period_seconds        = 5
        failure_threshold     = 24
      }
      liveness_probe {
        http_get { path = "/health" }
        period_seconds = 30
      }
    }
  }
  depends_on = [google_secret_manager_secret_version.s, google_secret_manager_secret_iam_member.api, google_project_iam_member.api_sql, google_kms_crypto_key_iam_member.api_kms]
}

# ---------------- Cloud Run: web app ----------------
resource "google_cloud_run_v2_service" "app" {
  name     = "pt-app"
  location = var.region
  ingress  = "INGRESS_TRAFFIC_INTERNAL_LOAD_BALANCER"
  template {
    scaling {
      min_instance_count = 0
      max_instance_count = 5
    }
    containers {
      image = local.image_app
      ports { container_port = 8080 }
      resources { limits = { cpu = "1", memory = "256Mi" } }
    }
  }
  depends_on = [google_project_service.apis]
}

# The services are private behind the load balancer (ingress above); the LB itself needs invoke rights.
resource "google_cloud_run_v2_service_iam_member" "api_public" {
  name     = google_cloud_run_v2_service.api.name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}
resource "google_cloud_run_v2_service_iam_member" "app_public" {
  name     = google_cloud_run_v2_service.app.name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}

# ---------------- Load balancer with post-quantum TLS ----------------
resource "google_compute_region_network_endpoint_group" "api" {
  name                  = "pt-api-neg"
  region                = var.region
  network_endpoint_type = "SERVERLESS"
  cloud_run { service = google_cloud_run_v2_service.api.name }
}
resource "google_compute_region_network_endpoint_group" "app" {
  name                  = "pt-app-neg"
  region                = var.region
  network_endpoint_type = "SERVERLESS"
  cloud_run { service = google_cloud_run_v2_service.app.name }
}

resource "google_compute_security_policy" "edge" {
  name = "pt-edge"
  type = "CLOUD_ARMOR"

  rule {
    action      = "throttle"
    priority    = 1000
    description = "Slow down sign-in code requests per IP"
    match {
      expr { expression = "request.path.startsWith('/api/auth/start') || request.path.startsWith('/api/auth/verify')" }
    }
    rate_limit_options {
      conform_action = "allow"
      exceed_action  = "deny(429)"
      enforce_on_key = "IP"
      rate_limit_threshold {
        count        = 20
        interval_sec = 60
      }
    }
  }
  rule {
    action      = "allow"
    priority    = 2147483647
    description = "Default allow"
    match {
      versioned_expr = "SRC_IPS_V1"
      config { src_ip_ranges = ["*"] }
    }
  }
}

resource "google_compute_backend_service" "api" {
  name                  = "pt-api-backend"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  protocol              = "HTTPS"
  security_policy       = google_compute_security_policy.edge.id
  backend { group = google_compute_region_network_endpoint_group.api.id }
  log_config {
    enable      = true
    sample_rate = 1.0
  }
}
resource "google_compute_backend_service" "app" {
  name                  = "pt-app-backend"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  protocol              = "HTTPS"
  security_policy       = google_compute_security_policy.edge.id
  enable_cdn            = false
  backend { group = google_compute_region_network_endpoint_group.app.id }
}

# ---------------- Public website (optional: set site_domain) ----------------
resource "google_cloud_run_v2_service" "site" {
  count    = local.site ? 1 : 0
  name     = "pt-site"
  location = var.region
  ingress  = "INGRESS_TRAFFIC_INTERNAL_LOAD_BALANCER"
  template {
    scaling {
      min_instance_count = 0
      max_instance_count = 5
    }
    containers {
      image = local.image_site
      ports { container_port = 8080 }
      resources { limits = { cpu = "1", memory = "256Mi" } }
    }
  }
  depends_on = [google_project_service.apis]
}
resource "google_cloud_run_v2_service_iam_member" "site_public" {
  count    = local.site ? 1 : 0
  name     = google_cloud_run_v2_service.site[0].name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}
resource "google_compute_region_network_endpoint_group" "site" {
  count                 = local.site ? 1 : 0
  name                  = "pt-site-neg"
  region                = var.region
  network_endpoint_type = "SERVERLESS"
  cloud_run { service = google_cloud_run_v2_service.site[0].name }
}
resource "google_compute_backend_service" "site" {
  count                 = local.site ? 1 : 0
  name                  = "pt-site-backend"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  protocol              = "HTTPS"
  security_policy       = google_compute_security_policy.edge.id
  backend { group = google_compute_region_network_endpoint_group.site[0].id }
}

resource "google_compute_url_map" "https" {
  name            = "pt-https"
  default_service = google_compute_backend_service.app.id
  host_rule {
    hosts        = [var.domain]
    path_matcher = "main"
  }
  path_matcher {
    name            = "main"
    default_service = google_compute_backend_service.app.id
    path_rule {
      paths   = ["/api", "/api/*", "/hubs/*", "/health"]
      service = google_compute_backend_service.api.id
    }
  }
  dynamic "host_rule" {
    for_each = local.site ? [1] : []
    content {
      hosts        = [var.site_domain, "www.${var.site_domain}"]
      path_matcher = "site"
    }
  }
  dynamic "path_matcher" {
    for_each = local.site ? [1] : []
    content {
      name            = "site"
      default_service = google_compute_backend_service.site[0].id
    }
  }
}

resource "google_compute_managed_ssl_certificate" "main" {
  name = "pt-cert"
  managed { domains = local.site ? [var.domain, var.site_domain, "www.${var.site_domain}"] : [var.domain] }
}

# Hybrid post-quantum key exchange (X25519 + ML-KEM-768) for every browser that supports it.
# TLS 1.2 stays allowed for older phones; they get classical TLS, everyone on TLS 1.3 gets post-quantum.
resource "google_compute_ssl_policy" "pq" {
  name                      = "pt-post-quantum"
  profile                   = "MODERN"
  min_tls_version           = "TLS_1_2"
  post_quantum_key_exchange = "ENABLED"
}

resource "google_compute_target_https_proxy" "main" {
  name             = "pt-https-proxy"
  url_map          = google_compute_url_map.https.id
  ssl_certificates = [google_compute_managed_ssl_certificate.main.id]
  ssl_policy       = google_compute_ssl_policy.pq.id
}

resource "google_compute_global_address" "main" {
  name = "pt-ip"
}

resource "google_compute_global_forwarding_rule" "https" {
  name                  = "pt-https"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  ip_address            = google_compute_global_address.main.address
  port_range            = "443"
  target                = google_compute_target_https_proxy.main.id
}

# Plain HTTP only redirects to HTTPS.
resource "google_compute_url_map" "redirect" {
  name = "pt-http-redirect"
  default_url_redirect {
    https_redirect = true
    strip_query    = false
  }
}
resource "google_compute_target_http_proxy" "redirect" {
  name    = "pt-http-proxy"
  url_map = google_compute_url_map.redirect.id
}
resource "google_compute_global_forwarding_rule" "http" {
  name                  = "pt-http"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  ip_address            = google_compute_global_address.main.address
  port_range            = "80"
  target                = google_compute_target_http_proxy.redirect.id
}

# ---------------- Uptime and alerts ----------------
resource "google_monitoring_notification_channel" "email" {
  display_name = "Project Tracker on-call"
  type         = "email"
  labels       = { email_address = var.alert_email }
}

resource "google_monitoring_uptime_check_config" "health" {
  display_name = "Project Tracker health"
  timeout      = "10s"
  period       = "60s"
  http_check {
    path         = "/health"
    port         = 443
    use_ssl      = true
    validate_ssl = true
  }
  monitored_resource {
    type   = "uptime_url"
    labels = { project_id = var.project_id, host = var.domain }
  }
  selected_regions = ["ASIA_PACIFIC", "EUROPE", "USA_VIRGINIA"]
}

resource "google_monitoring_alert_policy" "down" {
  display_name = "Project Tracker is down"
  combiner     = "OR"
  conditions {
    display_name = "Health check failing"
    condition_threshold {
      filter          = "resource.type = \"uptime_url\" AND metric.type = \"monitoring.googleapis.com/uptime_check/check_passed\" AND metric.label.check_id = \"${google_monitoring_uptime_check_config.health.uptime_check_id}\""
      comparison      = "COMPARISON_GT"
      threshold_value = 1
      duration        = "120s"
      aggregations {
        alignment_period     = "60s"
        per_series_aligner   = "ALIGN_NEXT_OLDER"
        cross_series_reducer = "REDUCE_COUNT_FALSE"
        group_by_fields      = ["resource.label.*"]
      }
    }
  }
  notification_channels = [google_monitoring_notification_channel.email.id]
}

resource "google_monitoring_alert_policy" "errors" {
  display_name = "Project Tracker server errors"
  combiner     = "OR"
  conditions {
    display_name = "5xx responses from the API"
    condition_threshold {
      filter          = "resource.type = \"cloud_run_revision\" AND resource.label.service_name = \"pt-api\" AND metric.type = \"run.googleapis.com/request_count\" AND metric.label.response_code_class = \"5xx\""
      comparison      = "COMPARISON_GT"
      threshold_value = 5
      duration        = "300s"
      aggregations {
        alignment_period   = "300s"
        per_series_aligner = "ALIGN_SUM"
      }
    }
  }
  notification_channels = [google_monitoring_notification_channel.email.id]
}

# Log every use of the encryption key (Cloud KMS data-access audit logs are off by default).
resource "google_project_iam_audit_config" "kms" {
  project = var.project_id
  service = "cloudkms.googleapis.com"
  audit_log_config { log_type = "DATA_READ" }
  audit_log_config { log_type = "DATA_WRITE" }
}
