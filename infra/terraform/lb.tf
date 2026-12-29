# ---------------- HTTPS load balancer with post-quantum TLS and Cloud Armor ----------------

resource "google_compute_region_network_endpoint_group" "api" {
  name                  = "pt-api-neg"
  region                = var.region
  network_endpoint_type = "SERVERLESS"
  cloud_run { service = google_cloud_run_v2_service.api.name }
}

resource "google_compute_region_network_endpoint_group" "web" {
  for_each              = google_cloud_run_v2_service.web
  name                  = "${each.value.name}-neg"
  region                = var.region
  network_endpoint_type = "SERVERLESS"
  cloud_run { service = each.value.name }
}

# ---------------- Cloud Armor ----------------
locals {
  # OWASP Top 10 rules (Google's ModSecurity CRS 3.3), lowest sensitivity to avoid blocking normal
  # use such as chat messages that mention code. (No method-enforcement rule: the API uses PUT, PATCH and DELETE.)
  # They start in preview (logged, not enforced): check the
  # logs for a week, then set armor_enforce_owasp = true. They have the lowest priority numbers because
  # Cloud Armor stops at the first matching rule that isn't in preview, and the rate limits below match everything.
  owasp_rules = {
    500 = "sqli-v33-stable"
    501 = "xss-v33-stable"
    502 = "lfi-v33-stable"
    503 = "rfi-v33-stable"
    504 = "rce-v33-stable"
    506 = "scannerdetection-v33-stable"
    507 = "protocolattack-v33-stable"
    508 = "sessionfixation-v33-stable"
  }
}

resource "google_compute_security_policy" "edge" {
  name        = "pt-edge"
  type        = "CLOUD_ARMOR"
  description = "Rate limits and OWASP rules in front of Project Tracker"

  adaptive_protection_config {
    layer_7_ddos_defense_config { enable = true }
  }

  rule {
    action      = "throttle"
    priority    = 1000
    description = "Sign-in code requests: 20 a minute per IP"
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
    action      = "throttle"
    priority    = 1100
    description = "Everything else: ${var.armor_requests_per_minute} requests a minute per IP"
    match {
      versioned_expr = "SRC_IPS_V1"
      config { src_ip_ranges = ["*"] }
    }
    rate_limit_options {
      conform_action = "allow"
      exceed_action  = "deny(429)"
      enforce_on_key = "IP"
      rate_limit_threshold {
        count        = var.armor_requests_per_minute
        interval_sec = 60
      }
    }
  }

  dynamic "rule" {
    for_each = local.owasp_rules
    content {
      action      = "deny(403)"
      priority    = rule.key
      preview     = !var.armor_enforce_owasp
      description = "OWASP: ${rule.value}"
      match {
        expr { expression = "evaluatePreconfiguredWaf('${rule.value}', {'sensitivity': 1})" }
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
    sample_rate = 1.0 # needed for the API latency metric in monitoring.tf
  }
}

resource "google_compute_backend_service" "web" {
  for_each              = google_compute_region_network_endpoint_group.web
  name                  = "pt-${each.key}-backend"
  load_balancing_scheme = "EXTERNAL_MANAGED"
  protocol              = "HTTPS"
  security_policy       = google_compute_security_policy.edge.id
  # Static files are served from Google's edge cache near the visitor. The cache follows the
  # Cache-Control headers nginx sets: hashed assets for a year, HTML revalidated every time.
  enable_cdn       = true
  compression_mode = "AUTOMATIC" # Brotli or gzip at the edge, whichever the browser supports
  cdn_policy {
    cache_mode                   = "USE_ORIGIN_HEADERS"
    serve_while_stale            = 86400
    signed_url_cache_max_age_sec = 0
  }
  backend { group = each.value.id }
  log_config {
    enable      = true
    sample_rate = 0.2
  }
}

# ---------------- Routing ----------------
# App domain: /api, /hubs and /health go to the API, everything else to the web app (same origin: no CORS).
# Optional api_domain: the whole host goes to the API, for integrations. Site domain (+ www): the website.
resource "google_compute_url_map" "https" {
  name            = "pt-https"
  default_service = google_compute_backend_service.web["app"].id

  host_rule {
    hosts        = [var.domain]
    path_matcher = "app"
  }
  path_matcher {
    name            = "app"
    default_service = google_compute_backend_service.web["app"].id
    path_rule {
      paths   = ["/api", "/api/*", "/hubs/*", "/health"]
      service = google_compute_backend_service.api.id
    }
  }

  dynamic "host_rule" {
    for_each = local.api_host ? [1] : []
    content {
      hosts        = [var.api_domain]
      path_matcher = "api"
    }
  }
  dynamic "path_matcher" {
    for_each = local.api_host ? [1] : []
    content {
      name            = "api"
      default_service = google_compute_backend_service.api.id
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
      default_service = google_compute_backend_service.web["site"].id
    }
  }
}

# ---------------- Certificates ----------------
locals {
  cert_domains = compact(concat(
    [var.domain],
    local.api_host ? [var.api_domain] : [],
    local.site ? [var.site_domain, "www.${var.site_domain}"] : [],
  ))
}

# Google-managed certificate, renewed automatically. The name changes with the domain list, and the
# new certificate is created before the old one is removed, so adding a domain causes no downtime.
resource "google_compute_managed_ssl_certificate" "main" {
  name = "pt-cert-${substr(sha256(join(",", local.cert_domains)), 0, 8)}"
  managed { domains = local.cert_domains }
  lifecycle { create_before_destroy = true }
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
  labels                = local.labels
}

# Plain HTTP only redirects to HTTPS.
resource "google_compute_url_map" "redirect" {
  name = "pt-http-redirect"
  default_url_redirect {
    https_redirect         = true
    redirect_response_code = "MOVED_PERMANENTLY_DEFAULT"
    strip_query            = false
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
  labels                = local.labels
}
