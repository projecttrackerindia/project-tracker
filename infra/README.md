# Infrastructure

Everything runs on Google Cloud in one India region (set by `region` in `terraform/variables.tf`), so data,
backups, secrets and keys stay in India.

- **Going live for the first time:** follow [docs/GO-LIVE.md](../docs/GO-LIVE.md) step by step.
- **Deploys, rollbacks, restores, key rotation, incidents:** [docs/RUNBOOK.md](../docs/RUNBOOK.md).

## What Terraform creates

| File | Contents |
|---|---|
| `terraform/main.tf` | APIs, image registry (keeps the 20 newest images), private network |
| `terraform/security.tf` | Cloud KMS key (HSM, rotated every 90 days, every use audit-logged), Secret Manager secrets, least-privilege service accounts, keyless GitHub deploys (Workload Identity Federation) |
| `terraform/database.tf` | Cloud SQL PostgreSQL 16: private IP only, TLS with certificate check, daily backups + point-in-time recovery, deletion protection, optional standby; optional Redis |
| `terraform/run.tf` | Cloud Run: `pt-api`, `pt-app`, `pt-site` and the `pt-migrate` job |
| `terraform/lb.tf` | HTTPS load balancer with **post-quantum TLS** (X25519MLKEM768), managed certificates, HTTP→HTTPS redirect, Cloud Armor (rate limits, OWASP rules, adaptive DDoS protection), edge cache for the static sites |
| `terraform/monitoring.tf` | Uptime checks, alerts (down, 5xx, slow API, database CPU/disk/memory), log retention, budget alert |

## Commands

```bash
cd infra/terraform
terraform init -backend-config="bucket=<project-id>-tfstate"
terraform plan
terraform apply
```

`terraform.tfvars` holds passwords: it is git-ignored, never commit it. State is in the private bucket above.

## Local, all in one

`docker compose up --build` in the repository root runs the database, API and web app on http://localhost:8080.

## WhatsApp reminders (optional)

1. Set up the WhatsApp Business Platform (Cloud API) in Meta Business Manager with a phone number.
2. Get a template named **`timesheet_reminder`** approved (Utility category) with one body variable: the due time.
3. Set `whatsapp_phone_number_id` and `whatsapp_access_token` in `terraform.tfvars` and apply.

Only people who add their number and turn on WhatsApp in their profile get messages.
