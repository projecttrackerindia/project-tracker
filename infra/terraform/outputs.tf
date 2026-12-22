output "ip_address" {
  description = "Point your domain's A record here. The HTTPS certificate is issued once DNS resolves (can take up to an hour)."
  value       = google_compute_global_address.main.address
}

output "image_repository" {
  value = "${var.region}-docker.pkg.dev/${var.project_id}/${google_artifact_registry_repository.images.repository_id}"
}

output "kms_key" {
  value = google_kms_crypto_key.data.id
}

output "database_instance" {
  value = google_sql_database_instance.main.connection_name
}
