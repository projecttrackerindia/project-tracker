# Deploying to Google Cloud (Mumbai)

Everything runs in **asia-south1 (Mumbai)**, so data stays in India.

## What you need

- A Google Cloud project with billing turned on, and the `gcloud` and `terraform` (1.6 or newer) tools.
- A domain or subdomain for the app, e.g. `app.yourcompany.in`.
- An SMTP account for emails. **Amazon SES (Mumbai)**, Zoho ZeptoMail and SendGrid all work.

## 1. Set up email so it doesn't land in spam

At your DNS provider, for the domain in `email_from`:

- **SPF:** a TXT record allowing your provider, e.g. `v=spf1 include:amazonses.com ~all`
- **DKIM:** the CNAME or TXT records your provider gives you
- **DMARC:** start with `v=DMARC1; p=none; rua=mailto:dmarc@yourcompany.in`, then tighten to `p=quarantine` after a few weeks

## 2. Create the cloud resources

```bash
cd infra/terraform
cp terraform.tfvars.example terraform.tfvars   # fill it in; never commit it
gcloud auth application-default login
terraform init
terraform apply
```

This creates the image registry, KMS key (HSM-backed, rotated every 90 days), Cloud SQL PostgreSQL 16 (daily backups kept for 7 days, point-in-time recovery, encrypted connections only), secrets, both Cloud Run services, the HTTPS load balancer with the **post-quantum SSL policy**, Cloud Armor, an uptime check and alerts.

The first `apply` stops at the Cloud Run services because the images don't exist yet. Push them (step 3), then run `terraform apply` again.

## 3. Push the first images

```bash
REPO=$(terraform output -raw image_repository)
gcloud auth configure-docker asia-south1-docker.pkg.dev
docker build -t $REPO/api:latest ../../backend && docker push $REPO/api:latest
docker build -t $REPO/app:latest ../../app && docker push $REPO/app:latest
terraform apply
```

## 4. Point your domain

Create an **A record** for your domain pointing to `terraform output ip_address`. Google issues the HTTPS certificate automatically once DNS resolves (usually 15–60 minutes).

To check post-quantum TLS is working, open the site in Chrome, open DevTools → **Security**, and look for `X25519MLKEM768` as the key exchange.

## 5. Deploy from GitHub (optional, keyless)

Set up Workload Identity Federation once, so GitHub can deploy without stored keys:

```bash
gcloud iam service-accounts create pt-deploy
# Give it: roles/run.developer, roles/artifactregistry.writer, roles/iam.serviceAccountUser (on pt-api)
gcloud iam workload-identity-pools create github --location=global
gcloud iam workload-identity-pools providers create-oidc github --location=global --workload-identity-pool=github \
  --issuer-uri=https://token.actions.githubusercontent.com \
  --attribute-mapping=google.subject=assertion.sub,attribute.repository=assertion.repository \
  --attribute-condition="assertion.repository=='projecttrackerindia/project-tracker'"
```

Then in GitHub → Settings → Variables, add `GCP_PROJECT_ID`, `GCP_WORKLOAD_IDENTITY_PROVIDER` and `GCP_DEPLOY_SERVICE_ACCOUNT`, and run the **Deploy** workflow from the Actions tab.

## WhatsApp reminders (optional)

1. Set up the WhatsApp Business Platform (Cloud API) in Meta Business Manager with a phone number.
2. Get a template named **`timesheet_reminder`** approved (Utility category) with one body variable: the due time (for example "4:00 PM").
3. Set `whatsapp_phone_number_id` and `whatsapp_access_token` in `terraform.tfvars` and apply.

Only people who add their number and turn on WhatsApp in their profile get messages.

## Costs (rough, Mumbai, before free tiers)

| Item | Approx. per month |
|---|---|
| Cloud SQL `db-custom-1-3840`, 10 GB SSD, backups | ₹4,500–5,500 |
| Cloud Run API (1 instance always on) | ₹2,500–3,500 |
| Load balancer + Cloud Armor | ₹2,000–2,500 |
| KMS (HSM key) + Secret Manager + monitoring | under ₹500 |

High availability for the database (`db_high_availability = true`) roughly doubles the database line. Check the Google Cloud pricing calculator for current rates.

## Backups and restore

Cloud SQL takes a backup every night at 3:00 AM IST and keeps 7. Point-in-time recovery lets you restore to any second in the last 7 days:

```bash
gcloud sql instances clone project-tracker-db project-tracker-db-restore --point-in-time "2026-12-20T10:00:00Z"
```

Test a restore once a quarter.
