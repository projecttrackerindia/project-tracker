# ---------------- Files sent in chats ----------------
# Private bucket in the same India region. The API encrypts every file with the workspace key before it gets here,
# and it is the only thing that can read or write: no public access, no signed links.
resource "google_storage_bucket" "files" {
  name                        = "${var.project_id}-pt-files"
  location                    = var.region
  uniform_bucket_level_access = true
  public_access_prevention    = "enforced"
  force_destroy               = false
  labels                      = local.labels

  # Undo window for mistakes. Files people delete are gone for good after this.
  soft_delete_policy { retention_duration_seconds = 604800 }

  depends_on = [google_project_service.apis]
}

resource "google_storage_bucket_iam_member" "api_files" {
  bucket = google_storage_bucket.files.name
  role   = "roles/storage.objectUser"
  member = "serviceAccount:${google_service_account.api.email}"
}
