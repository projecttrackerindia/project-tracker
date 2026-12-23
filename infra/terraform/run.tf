# ---------------- Cloud Run ----------------
# Images: Terraform creates each service with var.image_tag; after that the Deploy workflow
# (.github/workflows/deploy.yml) rolls out new images, so Terraform ignores image changes.

locals {
  api_env = {
    ASPNETCORE_ENVIRONMENT  = "Production"
    App__PublicUrl          = "https://${var.domain}"
    App__AllowedOrigins     = "https://${var.domain}"
    Auth__SecureCookies     = "true"
    Encryption__Provider    = "GcpKms"
    Email__Provider         = "Smtp"
    Smtp__Host              = var.smtp_host
    Smtp__Port              = tostring(var.smtp_port)
    Smtp__User              = var.smtp_user
    Smtp__From              = var.email_from
    WhatsApp__Provider      = var.whatsapp_phone_number_id == "" ? "Log" : "CloudApi"
    WhatsApp__PhoneNumberId = var.whatsapp_phone_number_id
    Files__Provider         = "Gcs"
    Files__GcsBucket        = google_storage_bucket.files.name
    Google__ClientId        = var.google_client_id
    Database__AutoMigrate   = "false" # the pt-migrate job changes the schema, before each rollout
    Network__ForwardLimit   = "2"     # trust 2 X-Forwarded-For hops (load balancer + Cloud Run front end) for per-IP limits
  }
  api_secret_env = merge({
    ConnectionStrings__Default = "pt-db-connection"
    Auth__JwtKey               = "pt-jwt-key"
    Auth__CodePepper           = "pt-code-pepper"
    Encryption__GcpKmsKeyName  = "pt-kms-key-name"
    Smtp__Password             = "pt-smtp-password"
    Google__ClientSecret       = "pt-google-client-secret"
    WhatsApp__AccessToken      = "pt-whatsapp-token"
  }, var.redis_enabled ? { Redis__ConnectionString = "pt-redis" } : {})
}

# ---------------- API ----------------
resource "google_cloud_run_v2_service" "api" {
  name                = "pt-api"
  location            = var.region
  ingress             = "INGRESS_TRAFFIC_INTERNAL_LOAD_BALANCER" # reachable only through the load balancer
  deletion_protection = true
  labels              = local.labels

  template {
    service_account                  = google_service_account.api.email
    session_affinity                 = true    # a live chat connection stays on one instance
    timeout                          = "3600s" # live chat connections
    max_instance_request_concurrency = var.api_concurrency
    execution_environment            = "EXECUTION_ENVIRONMENT_GEN2"
    scaling {
      min_instance_count = var.api_min_instances
      max_instance_count = var.api_max_instances
    }
    vpc_access {
      egress = "PRIVATE_RANGES_ONLY" # database and Redis over the private network; KMS, email etc. as usual
      network_interfaces {
        network    = google_compute_network.main.id
        subnetwork = google_compute_subnetwork.run.id
      }
    }
    volumes {
      name = "db-ca"
      secret {
        secret = google_secret_manager_secret.s["pt-db-server-ca"].secret_id
        items {
          version = "latest"
          path    = "server-ca.pem"
        }
      }
    }
    containers {
      image = local.image_api
      ports { container_port = 8080 }
      resources {
        limits            = { cpu = var.api_cpu, memory = var.api_memory }
        cpu_idle          = false # keep CPU for background jobs (weekly report, reminders, email outbox)
        startup_cpu_boost = true
      }
      volume_mounts {
        name       = "db-ca"
        mount_path = "/secrets/db-ca"
      }
      dynamic "env" {
        for_each = merge(local.api_env, { Workers__Enabled = "true" })
        content {
          name  = env.key
          value = env.value
        }
      }
      dynamic "env" {
        for_each = local.api_secret_env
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
        initial_delay_seconds = 2
        period_seconds        = 3
        timeout_seconds       = 3
        failure_threshold     = 40 # up to 2 minutes for a cold start
      }
      liveness_probe {
        http_get { path = "/health" }
        period_seconds    = 30
        timeout_seconds   = 5
        failure_threshold = 3
      }
    }
  }

  lifecycle {
    ignore_changes = [template[0].containers[0].image, client, client_version]
    precondition {
      condition     = var.api_max_instances == 1 || var.redis_enabled
      error_message = "More than one API instance needs redis_enabled = true (live chat), and background jobs must move to Cloud Run Jobs first (docs/ROADMAP.md)."
    }
  }
  depends_on = [google_secret_manager_secret_version.s, google_secret_manager_secret_iam_member.api, google_kms_crypto_key_iam_member.api_kms]
}

# ---------------- Database migrations (run by every deploy before the new API gets traffic) ----------------
resource "google_cloud_run_v2_job" "migrate" {
  name                = "pt-migrate"
  location            = var.region
  deletion_protection = false
  labels              = local.labels

  template {
    task_count = 1
    template {
      service_account       = google_service_account.api.email
      timeout               = "900s"
      max_retries           = 0 # a failed migration stops the deploy; never retry blindly
      execution_environment = "EXECUTION_ENVIRONMENT_GEN2"
      vpc_access {
        egress = "PRIVATE_RANGES_ONLY"
        network_interfaces {
          network    = google_compute_network.main.id
          subnetwork = google_compute_subnetwork.run.id
        }
      }
      volumes {
        name = "db-ca"
        secret {
          secret = google_secret_manager_secret.s["pt-db-server-ca"].secret_id
          items {
            version = "latest"
            path    = "server-ca.pem"
          }
        }
      }
      containers {
        image = local.image_migrat
        resources { limits = { cpu = "1", memory = "512Mi" } }
        volume_mounts {
          name       = "db-ca"
          mount_path = "/secrets/db-ca"
        }
        dynamic "env" {
          for_each = merge(local.api_env, { Workers__Enabled = "false" })
          content {
            name  = env.key
            value = env.value
          }
        }
        dynamic "env" {
          for_each = local.api_secret_env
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
      }
    }
  }

  lifecycle { ignore_changes = [template[0].template[0].containers[0].image, client, client_version] }
  depends_on = [google_secret_manager_secret_version.s, google_secret_manager_secret_iam_member.api, google_kms_crypto_key_iam_member.api_kms]
}

# ---------------- Web app and public website (static files behind nginx) ----------------
locals {
  web_services = merge(
    { app = { name = "pt-app", image = local.image_app, min = var.app_min_instances } },
    local.site ? { site = { name = "pt-site", image = local.image_site, min = var.site_min_instances } } : {}
  )
}

resource "google_cloud_run_v2_service" "web" {
  for_each            = local.web_services
  name                = each.value.name
  location            = var.region
  ingress             = "INGRESS_TRAFFIC_INTERNAL_LOAD_BALANCER"
  deletion_protection = true
  labels              = local.labels

  template {
    service_account                  = google_service_account.web.email
    max_instance_request_concurrency = 250
    scaling {
      min_instance_count = each.value.min
      max_instance_count = 10
    }
    containers {
      image = each.value.image
      ports { container_port = 8080 }
      resources {
        limits            = { cpu = "1", memory = "256Mi" }
        cpu_idle          = true
        startup_cpu_boost = true
      }
      startup_probe {
        http_get { path = "/" }
        period_seconds    = 2
        timeout_seconds   = 2
        failure_threshold = 15
      }
      liveness_probe {
        http_get { path = "/" }
        period_seconds  = 60
        timeout_seconds = 3
      }
    }
  }

  lifecycle { ignore_changes = [template[0].containers[0].image, client, client_version] }
  depends_on = [google_project_service.apis]
}

# The services accept traffic only from the load balancer (ingress above); the load balancer itself
# calls them unauthenticated, so it needs invoke rights for allUsers.
resource "google_cloud_run_v2_service_iam_member" "api_invoker" {
  name     = google_cloud_run_v2_service.api.name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}

resource "google_cloud_run_v2_service_iam_member" "web_invoker" {
  for_each = google_cloud_run_v2_service.web
  name     = each.value.name
  location = var.region
  role     = "roles/run.invoker"
  member   = "allUsers"
}
