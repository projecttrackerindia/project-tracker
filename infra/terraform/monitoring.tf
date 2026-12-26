# ---------------- Uptime checks, alerts, log retention, budget ----------------

resource "google_monitoring_notification_channel" "email" {
  display_name = "Project Tracker on-call"
  type         = "email"
  labels       = { email_address = var.alert_email }
  depends_on   = [google_project_service.apis]
}

locals {
  uptime_targets = merge(
    { app = { host = var.domain, path = "/health", name = "App and API" } },
    local.site ? { site = { host = var.site_domain, path = "/", name = "Website" } } : {}
  )
  notify = [google_monitoring_notification_channel.email.id]
}

resource "google_monitoring_uptime_check_config" "up" {
  for_each     = local.uptime_targets
  display_name = "Project Tracker ${each.value.name}"
  timeout      = "10s"
  period       = "60s"
  http_check {
    path         = each.value.path
    port         = 443
    use_ssl      = true
    validate_ssl = true
    accepted_response_status_codes { status_class = "STATUS_CLASS_2XX" }
  }
  monitored_resource {
    type   = "uptime_url"
    labels = { project_id = var.project_id, host = each.value.host }
  }
  selected_regions = ["ASIA_PACIFIC", "EUROPE", "USA_VIRGINIA"]
}

resource "google_monitoring_alert_policy" "down" {
  for_each     = google_monitoring_uptime_check_config.up
  display_name = "${each.value.display_name} is down"
  combiner     = "OR"
  severity     = "CRITICAL"
  conditions {
    display_name = "Uptime check failing from 2 or more regions"
    condition_threshold {
      filter          = "resource.type = \"uptime_url\" AND metric.type = \"monitoring.googleapis.com/uptime_check/check_passed\" AND metric.label.check_id = \"${each.value.uptime_check_id}\""
      comparison      = "COMPARISON_GT"
      threshold_value = 1
      duration        = "120s"
      aggregations {
        alignment_period     = "60s"
        per_series_aligner   = "ALIGN_NEXT_OLDER"
        cross_series_reducer = "REDUCE_COUNT_FALSE"
        group_by_fields      = ["resource.label.host"]
      }
    }
  }
  documentation {
    content   = "The site isn't answering. Follow docs/RUNBOOK.md, section \"Incident\"."
    mime_type = "text/markdown"
  }
  notification_channels = local.notify
}

resource "google_monitoring_alert_policy" "errors" {
  display_name = "Project Tracker API errors (5xx)"
  combiner     = "OR"
  severity     = "ERROR"
  conditions {
    display_name = "More than ${var.alert_5xx_per_5min} server errors in 5 minutes"
    condition_threshold {
      filter          = "resource.type = \"cloud_run_revision\" AND resource.label.service_name = \"pt-api\" AND metric.type = \"run.googleapis.com/request_count\" AND metric.label.response_code_class = \"5xx\""
      comparison      = "COMPARISON_GT"
      threshold_value = var.alert_5xx_per_5min
      duration        = "0s"
      aggregations {
        alignment_period     = "300s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
      }
    }
  }
  documentation {
    content   = "Check the pt-api logs for the errors; roll back if they started with a deploy (docs/RUNBOOK.md)."
    mime_type = "text/markdown"
  }
  notification_channels = local.notify
}

# API latency from the load balancer logs, leaving out /hubs (live chat connections stay open for an hour
# and would make every percentile look slow).
resource "google_logging_metric" "api_latency" {
  name            = "pt_api_latency"
  description     = "API response time in seconds, without live chat connections"
  filter          = "resource.type=\"http_load_balancer\" AND resource.labels.backend_service_name=\"pt-api-backend\" AND NOT httpRequest.requestUrl:\"/hubs/\""
  value_extractor = "REGEXP_EXTRACT(httpRequest.latency, \"([0-9.]+)s\")"
  metric_descriptor {
    metric_kind = "DELTA"
    value_type  = "DISTRIBUTION"
    unit        = "s"
  }
  bucket_options {
    exponential_buckets {
      num_finite_buckets = 40
      growth_factor      = 1.4
      scale              = 0.01
    }
  }
}

resource "google_monitoring_alert_policy" "latency" {
  display_name = "Project Tracker API is slow"
  combiner     = "OR"
  severity     = "WARNING"
  conditions {
    display_name = "95% of API requests slower than ${var.alert_p95_latency_seconds} s for 10 minutes"
    condition_threshold {
      filter          = "metric.type = \"logging.googleapis.com/user/${google_logging_metric.api_latency.name}\""
      comparison      = "COMPARISON_GT"
      threshold_value = var.alert_p95_latency_seconds
      duration        = "600s"
      aggregations {
        alignment_period     = "300s"
        per_series_aligner   = "ALIGN_PERCENTILE_95"
        cross_series_reducer = "REDUCE_MAX"
      }
    }
  }
  notification_channels = local.notify
}

resource "google_monitoring_alert_policy" "db" {
  for_each = {
    cpu    = { metric = "cloudsql.googleapis.com/database/cpu/utilization", what = "CPU", threshold = 0.8 }
    disk   = { metric = "cloudsql.googleapis.com/database/disk/utilization", what = "disk space", threshold = 0.8 }
    memory = { metric = "cloudsql.googleapis.com/database/memory/utilization", what = "memory", threshold = 0.9 }
  }
  display_name = "Project Tracker database ${each.value.what} high"
  combiner     = "OR"
  severity     = "WARNING"
  conditions {
    display_name = "Database ${each.value.what} above ${floor(each.value.threshold * 100)}% for 10 minutes"
    condition_threshold {
      filter          = "resource.type = \"cloudsql_database\" AND resource.label.database_id = \"${var.project_id}:${google_sql_database_instance.main.name}\" AND metric.type = \"${each.value.metric}\""
      comparison      = "COMPARISON_GT"
      threshold_value = each.value.threshold
      duration        = "600s"
      aggregations {
        alignment_period   = "300s"
        per_series_aligner = "ALIGN_MEAN"
      }
    }
  }
  documentation {
    content   = "See docs/RUNBOOK.md, \"Database\": raise db_tier or db_disk_gb in terraform.tfvars and apply."
    mime_type = "text/markdown"
  }
  notification_channels = local.notify
}

# Keep application and request logs for var.log_retention_days (Google's default is 30).
resource "google_logging_project_bucket_config" "default" {
  project        = var.project_id
  location       = "global"
  bucket_id      = "_Default"
  retention_days = var.log_retention_days
}

# Optional monthly budget with emails at 50%, 90% and 100% (needs billing_account).
data "google_project" "this" {
  project_id = var.project_id
}

resource "google_billing_budget" "monthly" {
  count           = var.billing_account == "" ? 0 : 1
  billing_account = var.billing_account
  display_name    = "Project Tracker monthly budget"
  budget_filter {
    projects = ["projects/${data.google_project.this.number}"]
  }
  amount {
    specified_amount {
      currency_code = var.budget_currency
      units         = tostring(var.monthly_budget)
    }
  }
  threshold_rules { threshold_percent = 0.5 }
  threshold_rules { threshold_percent = 0.9 }
  threshold_rules { threshold_percent = 1.0 }
  threshold_rules {
    threshold_percent = 1.0
    spend_basis       = "FORECASTED_SPEND"
  }
  all_updates_rule {
    monitoring_notification_channels = local.notify
    disable_default_iam_recipients   = false
  }
  depends_on = [google_project_service.apis]
}
