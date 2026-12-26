# ---------------- Encryption keys (Cloud KMS) ----------------
# The key-encryption key never leaves KMS. The API asks KMS to wrap and unwrap each workspace's AES-256 data key.
resource "google_kms_key_ring" "main" {
  name       = "project-tracker"
  location   = var.region
  depends_on = [google_project_service.apis]
}

resource "google_kms_crypto_key" "data" {
  name            = "workspace-data-keys"
  key_ring        = google_kms_key_ring.main.id
  purpose         = "ENCRYPT_DECRYPT"
  rotation_period = "7776000s" # 90 days; older versions stay available to unwrap older keys
  labels          = local.labels
  version_template {
    algorithm        = "GOOGLE_SYMMETRIC_ENCRYPTION" # AES-256-GCM: symmetric, so not meaningfully weakened by quantum computers
    protection_level = var.kms_protection_level
  }
  lifecycle { prevent_destroy = true }
}

# Log every use of the encryption key (Cloud KMS data-access audit logs are off by default).
resource "google_project_iam_audit_config" "kms" {
  project = var.project_id
  service = "cloudkms.googleapis.com"
  audit_log_config { log_type = "DATA_READ" }
  audit_log_config { log_type = "DATA_WRITE" }
}

# ---------------- Service accounts (least privilege) ----------------
# pt-api: runs the API and the migration job. Only what it needs: its secrets, the KMS key, logs, metrics.
resource "google_service_account" "api" {
  account_id   = "pt-api"
  display_name = "Project Tracker API"
}

# pt-web: runs the two static sites. No permissions beyond writing logs and metrics.
resource "google_service_account" "web" {
  account_id   = "pt-web"
  display_name = "Project Tracker web app and website"
}

resource "google_kms_crypto_key_iam_member" "api_kms" {
  crypto_key_id = google_kms_crypto_key.data.id
  role          = "roles/cloudkms.cryptoKeyEncrypterDecrypter"
  member        = "serviceAccount:${google_service_account.api.email}"
}

resource "google_project_iam_member" "runtime" {
  for_each = {
    for pair in setproduct(["api", "web"], ["roles/logging.logWriter", "roles/monitoring.metricWriter"]) :
    "${pair[0]}-${pair[1]}" => { sa = pair[0], role = pair[1] }
  }
  project = var.project_id
  role    = each.value.role
  member  = "serviceAccount:${each.value.sa == "api" ? google_service_account.api.email : google_service_account.web.email}"
}

# ---------------- Secrets (Secret Manager, stored only in var.region) ----------------
resource "random_password" "db" {
  length  = 40
  special = false
}
resource "random_bytes" "jwt" { length = 64 }
resource "random_bytes" "pepper" { length = 32 }

locals {
  secrets = {
    "pt-db-connection"        = "Host=${google_sql_database_instance.main.private_ip_address};Port=5432;Database=${local.db_name};Username=${google_sql_user.api.name};Password=${random_password.db.result};SSL Mode=VerifyCA;Root Certificate=/secrets/db-ca/server-ca.pem;Maximum Pool Size=40"
    "pt-db-server-ca"         = google_sql_database_instance.main.server_ca_cert[0].cert
    "pt-jwt-key"              = random_bytes.jwt.base64
    "pt-code-pepper"          = random_bytes.pepper.base64
    "pt-kms-key-name"         = google_kms_crypto_key.data.id
    "pt-smtp-password"        = var.smtp_password
    "pt-google-client-secret" = var.google_client_secret == "" ? "unused" : var.google_client_secret
    "pt-whatsapp-token"       = var.whatsapp_access_token == "" ? "unused" : var.whatsapp_access_token
    "pt-redis"                = var.redis_enabled ? "${google_redis_instance.backplane[0].host}:${google_redis_instance.backplane[0].port},password=${google_redis_instance.backplane[0].auth_string},abortConnect=false" : "unused"
  }
}

resource "google_secret_manager_secret" "s" {
  for_each  = local.secrets
  secret_id = each.key
  labels    = local.labels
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

# ---------------- Keyless deploys from GitHub (Workload Identity Federation) ----------------
# GitHub Actions swaps its short-lived OIDC token for Google credentials: no service account keys exist.
# Only jobs in the "production" environment of var.github_repository can do this, and that environment
# requires a reviewer's approval in GitHub.
resource "google_iam_workload_identity_pool" "github" {
  workload_identity_pool_id = "github"
  display_name              = "GitHub Actions"
  depends_on                = [google_project_service.apis]
}

resource "google_iam_workload_identity_pool_provider" "github" {
  workload_identity_pool_id          = google_iam_workload_identity_pool.github.workload_identity_pool_id
  workload_identity_pool_provider_id = "github"
  display_name                       = "GitHub"
  attribute_mapping = {
    "google.subject"         = "assertion.sub"
    "attribute.repository"   = "assertion.repository"
    "attribute.environment"  = "assertion.environment"
    "attribute.workflow_ref" = "assertion.job_workflow_ref"
  }
  attribute_condition = "assertion.repository == '${var.github_repository}' && assertion.environment == 'production'"
  oidc { issuer_uri = "https://token.actions.githubusercontent.com" }
}

resource "google_service_account" "deploy" {
  account_id   = "pt-deploy"
  display_name = "Project Tracker deploys from GitHub"
}

resource "google_service_account_iam_member" "deploy_wif" {
  service_account_id = google_service_account.deploy.name
  role               = "roles/iam.workloadIdentityUser"
  member             = "principalSet://iam.googleapis.com/${google_iam_workload_identity_pool.github.name}/attribute.repository/${var.github_repository}"
}

# Deploys push images, roll out new revisions, run the migration job and move traffic back on failure.
resource "google_project_iam_member" "deploy_run" {
  project = var.project_id
  role    = "roles/run.developer"
  member  = "serviceAccount:${google_service_account.deploy.email}"
}

resource "google_artifact_registry_repository_iam_member" "deploy_push" {
  location   = google_artifact_registry_repository.images.location
  repository = google_artifact_registry_repository.images.name
  role       = "roles/artifactregistry.writer"
  member     = "serviceAccount:${google_service_account.deploy.email}"
}

# A deploy creates revisions that run as these accounts, so it may "act as" them (and nothing else).
resource "google_service_account_iam_member" "deploy_act_as" {
  for_each           = { api = google_service_account.api.name, web = google_service_account.web.name }
  service_account_id = each.value
  role               = "roles/iam.serviceAccountUser"
  member             = "serviceAccount:${google_service_account.deploy.email}"
}
