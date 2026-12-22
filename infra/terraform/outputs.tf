output "ip_address" {
  description = "Point every domain's A record here. HTTPS certificates are issued once DNS resolves (up to an hour)."
  value       = google_compute_global_address.main.address
}

output "dns_records" {
  description = "A records to create at your DNS provider."
  value       = { for d in local.cert_domains : d => "A ${google_compute_global_address.main.address}" }
}

output "image_repository" {
  value = local.registry
}

output "github_variables" {
  description = "Put these in GitHub → Settings → Environments → production → Variables."
  value = {
    GCP_PROJECT_ID                 = var.project_id
    GCP_REGION                     = var.region
    GCP_WORKLOAD_IDENTITY_PROVIDER = google_iam_workload_identity_pool_provider.github.name
    GCP_DEPLOY_SERVICE_ACCOUNT     = google_service_account.deploy.email
    APP_DOMAIN                     = var.domain
    SITE_DOMAIN                    = var.site_domain
  }
}

output "kms_key" {
  value = google_kms_crypto_key.data.id
}

output "database_instance" {
  value = google_sql_database_instance.main.connection_name
}
