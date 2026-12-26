# Project Tracker on Google Cloud, in an India region (var.region), so data stays in India.
#
#   Browser ──TLS 1.3 + X25519MLKEM768 (post-quantum)──▶ HTTPS load balancer + Cloud Armor
#      app domain:  /api, /hubs, /health ─▶ Cloud Run "pt-api" ──private VPC──▶ Cloud SQL PostgreSQL 16 (private IP only)
#                   everything else      ─▶ Cloud Run "pt-app"        └──▶ Cloud KMS wraps each workspace's data key
#      site domain: everything           ─▶ Cloud Run "pt-site"
#
# Files: main.tf (this: providers, APIs, registry, network), security.tf (keys, secrets, service accounts,
# keyless GitHub deploys), database.tf, run.tf (Cloud Run services and the migration job), lb.tf
# (load balancer, certificates, Cloud Armor), monitoring.tf (uptime, alerts, logs, budget).
# How to use it: docs/GO-LIVE.md. Day-to-day operations: docs/RUNBOOK.md.

terraform {
  required_version = ">= 1.6"
  required_providers {
    google = { source = "hashicorp/google", version = ">= 7.0, < 9.0" }
    random = { source = "hashicorp/random", version = ">= 3.6, < 4.0" }
  }
  # State holds the generated database password and keys: keep it in a private, versioned bucket.
  #   terraform init -backend-config="bucket=<project>-tfstate"
  backend "gcs" {
    prefix = "project-tracker"
  }
}

provider "google" {
  project               = var.project_id
  region                = var.region
  billing_project       = var.project_id
  user_project_override = true # needed for the budget API when you run Terraform with your own login
}

locals {
  services = [
    "run.googleapis.com", "sqladmin.googleapis.com", "cloudkms.googleapis.com", "secretmanager.googleapis.com",
    "artifactregistry.googleapis.com", "compute.googleapis.com", "monitoring.googleapis.com", "logging.googleapis.com",
    "servicenetworking.googleapis.com", "iam.googleapis.com", "iamcredentials.googleapis.com", "sts.googleapis.com",
    "cloudresourcemanager.googleapis.com", "billingbudgets.googleapis.com", "redis.googleapis.com",
    "storage.googleapis.com", "meet.googleapis.com",
  ]
  registry     = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}"
  image_api    = "${local.registry}/api:${var.image_tag}"
  image_app    = "${local.registry}/app:${var.image_tag}"
  image_site   = "${local.registry}/site:${var.image_tag}"
  image_migrat = "${local.registry}/migrate:${var.image_tag}"
  site         = var.site_domain != ""
  api_host     = var.api_domain != ""
  db_name      = "project_tracker"
  labels       = { app = "project-tracker", managed-by = "terraform" }
}

resource "google_project_service" "apis" {
  for_each           = toset(local.services)
  service            = each.value
  disable_on_destroy = false
}

# ---------------- Container images ----------------
resource "google_artifact_registry_repository" "images" {
  location      = var.region
  repository_id = "project-tracker"
  format        = "DOCKER"
  description   = "Project Tracker images, tagged with the git commit"
  labels        = local.labels

  # Keep the 20 newest images of each kind (enough to roll back weeks), delete the rest after 30 days.
  cleanup_policy_dry_run = false
  cleanup_policies {
    id     = "keep-recent"
    action = "KEEP"
    most_recent_versions { keep_count = 20 }
  }
  cleanup_policies {
    id     = "delete-old"
    action = "DELETE"
    condition {
      tag_state  = "ANY"
      older_than = "2592000s"
    }
  }
  depends_on = [google_project_service.apis]
}

# ---------------- Private network ----------------
# Cloud SQL and Redis get private addresses only; Cloud Run reaches them through direct VPC egress.
resource "google_compute_network" "main" {
  name                    = "pt-vpc"
  auto_create_subnetworks = false
  depends_on              = [google_project_service.apis]
}

resource "google_compute_subnetwork" "run" {
  name                     = "pt-run"
  region                   = var.region
  network                  = google_compute_network.main.id
  ip_cidr_range            = "10.10.0.0/24"
  private_ip_google_access = true
}

resource "google_compute_global_address" "private_services" {
  name          = "pt-private-services"
  purpose       = "VPC_PEERING"
  address_type  = "INTERNAL"
  prefix_length = 20
  network       = google_compute_network.main.id
}

resource "google_service_networking_connection" "private_services" {
  network                 = google_compute_network.main.id
  service                 = "servicenetworking.googleapis.com"
  reserved_peering_ranges = [google_compute_global_address.private_services.name]
}
