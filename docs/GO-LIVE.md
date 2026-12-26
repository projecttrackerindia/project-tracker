# Going live

The steps to put Project Tracker on the internet for the first time, in order. Each step says **who** does it:

- **Owner**: needs your accounts, money, a legal decision or a login only you have.
- **Engineer**: whoever runs the commands (can be you, following along). Everything runs from
  **Google Cloud Shell** (console.cloud.google.com → the `>_` button), which already has `gcloud`,
  `terraform`, `docker` and `git`, so nothing needs installing.

Plan for about half a day, plus up to 48 hours for DNS and email checks to settle.

---

## Fast route: beside the current site (about 20 minutes)

projecttracker.in already runs an earlier product on a Google Cloud server. `deploy/side-by-side/go-live.sh` puts this app on the
same server at `app.projecttracker.in`, with its own database, encryption key and file bucket, using the current site's email settings.
The current site is not changed. In Google Cloud Shell, as the project owner:

    cd ~/project-tracker && git fetch origin rebuild/v2-foundation && git worktree add --detach ~/pt2 FETCH_HEAD
    cd ~/pt2 && ./deploy/side-by-side/go-live.sh

The server's disk must have 4 GB free; the script stops before touching anything if it doesn't. `./deploy/side-by-side/go-live.sh clean`
removes old release images that nothing uses (the 3 newest of each stay, and all stay in Google's registry).

**The public website.** `SITE=on ./deploy/side-by-side/go-live.sh` puts the new website on projecttracker.in; sign-in links of the earlier
site lead to the new app. The earlier site keeps running and its data is untouched, but it is only reachable at old.projecttracker.in, once
you add that DNS record. `SITE=off` in front of the same command gives the address back.

**A current web server.** Once: `./deploy/side-by-side/go-live.sh edge` replaces the earlier site's Caddy 2.8 with a current one: post-quantum
HTTPS, and far fewer rights on the server. Both addresses are off for some seconds. If the app doesn't answer afterwards, it goes back by itself.

**Keeping the bill small.** `./deploy/side-by-side/cheap.sh` stops the earlier site, moves the database from Cloud SQL onto the server and
makes the server smaller; `cheap.sh finish` then deletes Cloud SQL. The app is backed up every 6 hours to the bucket
`<project>-pt2-backups` and each backup is kept 30 days, so a lost server can cost up to 6 hours of work. The earlier site's whole database
is kept there as `earlier-site/earlier-site.dump`. To restore a backup: copy it to `/opt/pt2/dumps/` on the server, stop pt2-api, run
`pg_restore --clean --if-exists --no-owner` against pt2-db as `pt2`, then `local-db.sh roles`, and start pt2-api. `clean-account.sh` lists leftovers; `clean-account.sh delete` removes them.
Move back to a managed database once paying customers depend on the app.

**Payments.** The script takes the Razorpay key from Secret Manager (`razorpay-key-id`, `razorpay-key-secret`) without printing it. With a
live key, customers are really charged. `PAYMENTS=off` in front of the command goes live without online payment. Set `GSTIN=…` to add 18%
GST; without it no GST is charged, because an unregistered business must not collect it. Optional, for instant updates: in the Razorpay
dashboard add a webhook to `https://app.projecttracker.in/api/webhooks/razorpay` with the secret stored in `razorpay-webhook-secret` and
the `subscription.*` events. Without it the app checks by itself: while someone is paying, and every few hours.

**Assistant (Claude).** The script takes the key from the Secret Manager secret `ANTHROPIC_API_KEY` without printing it. Without that secret
the assistant stays hidden, and `AI=off` in front of the command removes a key that was set before. To set it up:

1. At platform.claude.com make a separate workspace and API key for this product, and set a monthly spend limit there too.
2. In Google Cloud, Secret Manager, create a secret named `ANTHROPIC_API_KEY` and paste the key as its value. Never put it in chat, email or git.
3. Run `go-live.sh` again. Each customer workspace still starts with the assistant off, until its owner or admin turns it on in Settings.

It pauses by itself when the month's estimated cost reaches the budget: $25 for the whole product unless you change it (free workspaces
pause at half of it). To change a setting, add a line to `/opt/pt2/api.env` on the server and run the script again:

| Setting | Default | What it does |
|---|---|---|
| `Ai__MonthlyBudgetUsd` | `25` | Budget for all workspaces together, in US dollars |
| `Ai__FreeShareOfBudget` | `0.5` | Part of the budget that free workspaces may use |
| `Ai__TeamUsdPerPerson`, `Ai__BusinessUsdPerPerson` | `0.25`, `0.50` | What a paid workspace may cost a month, per person (at least $1, at most $7.50) |
| `Ai__FreePerMonth` | `30` | Requests a month for a whole free workspace |
| `Ai__TeamPerPerson`, `Ai__BusinessPerPerson`, `Ai__EnterprisePerPerson` | `25`, `50`, `50` | Requests a month per person, shared by the workspace |
| `Ai__PerPersonPerDay` | `40` | Most requests one person can make in a day |
| `Ai__QuickModel`, `Ai__SmartModel` | `claude-haiku-5-5`, `claude-sonnet-5-5` | The smart model plans and answers questions; the quick one does the rest |

Prices for the cost estimate are in `AiOptions` (`Services/Ai.cs`). Check them against platform.claude.com/docs when you change a model. The
owner admin panel shows this month's requests, estimated cost and budget left, and has one switch that turns the assistant off for everyone.

**Owner admin panel.** Sign in with support@projecttracker.in (or the addresses in `ADMINS=…`) and open Owner admin panel in your menu.
Whoever can read that mailbox can open the panel, so turn on two-step verification for it.

- Update: `cd ~/pt2 && git fetch origin rebuild/v2-foundation && git checkout --detach FETCH_HEAD && ./deploy/side-by-side/go-live.sh`
- Take it off again: `./deploy/side-by-side/go-live.sh off` (data is kept).
- A release of the **current** site replaces its Caddyfile and so drops `app.projecttracker.in`: run the script again afterwards.
- **Do not merge this branch into main while the current site is live.** It removes that site's release, rollback, uptime and
  restore-test workflows.
- The server and database are small. Move to a larger server, or the full setup below, as the team grows.

The rest of this page is the full, separate setup.

## 1. Google Cloud project and billing (Owner)

1. Create a Google Cloud project, e.g. `projecttracker-prod`, at console.cloud.google.com.
2. Attach a billing account (Billing → Link a billing account). Note the billing account ID for the budget alert.
3. If the project is under a Google Workspace organisation with the *Domain restricted sharing* policy,
   allow `allUsers` as Cloud Run invoker for this project (the load balancer needs it; the services still
   accept traffic only from the load balancer).

## 2. Domain (Owner)

You need `projecttracker.in` at a registrar (GoDaddy, Namecheap, BigRock, Google/Squarespace, Cloudflare…),
with access to its DNS settings. The DNS records themselves come in step 7.

## 3. Mailbox for support@projecttracker.in (Owner)

`support@projecttracker.in` appears across the product, website, alerts and legal pages, so it must receive
mail. Use Google Workspace or Zoho Mail; add the MX records they give you.

## 4. Email sending for sign-in codes and reports (Owner, then Engineer)

Pick a sending service with servers in India or nearby: **Amazon SES** (India region), **Zoho ZeptoMail**
or **SendGrid**. Then:

1. Verify the domain `projecttracker.in` in that service.
2. Add at your DNS provider:
   - **SPF** (TXT on `projecttracker.in`): one record only, combining your mailbox and sender, e.g.
     `v=spf1 include:_spf.google.com include:amazonses.com ~all`
   - **DKIM**: the CNAME/TXT records the sender gives you (and the ones your mailbox provider gives you).
   - **DMARC** (TXT on `_dmarc.projecttracker.in`): `v=DMARC1; p=none; rua=mailto:support@projecttracker.in`.
     After 2–4 weeks of clean reports change `p=none` to `p=quarantine`.
3. Ask the service to move you out of its sandbox (SES) so you can send to anyone.
4. Create SMTP credentials. You'll put the host, username and password in `terraform.tfvars` (step 6).
   Sign-in codes arrive from `no-reply@projecttracker.in`.

## 4b. One-tap Google Meet calls (Owner, optional)

On the side-by-side server, follow `deploy/side-by-side/google-meet.md` instead of this section.

Calls work without this: people open Google Meet and paste the link. To let the app create the meeting for them:

1. In the Google Cloud project, open **Google Auth Platform**. Set the app name, logo, support@projecttracker.in, and
   `projecttracker.in` as an authorised domain.
2. Under **Data access**, add one scope: `https://www.googleapis.com/auth/meetings.space.created`.
   It can create meeting links and nothing else.
3. Under **Clients**, create a **Web application** client with the redirect address `https://app.projecttracker.in/meet/connected`.
4. Put the client ID and secret in `terraform.tfvars` (`google_client_id`, `google_client_secret`).
5. Under **Audience**, press **Publish app**. In "Testing", Google ends the connection after 7 days.
6. In the app, open **Owner admin panel → Controls → Google Meet calls** and press **Connect Google** once, with the account
   that should host everyone's calls. Nobody else needs to connect anything.

## 5. Terraform state bucket (Engineer)

First `git clone https://github.com/projecttrackerindia/project-tracker && cd project-tracker` in Cloud Shell.

In every command below, `REGION` is the `region` default in `infra/terraform/variables.tf` (an India
region). Set it once per Cloud Shell session:

```bash
REGION=$(sed -n '/variable "region"/,/}/s/.*default *= *"\(.*\)"/\1/p' infra/terraform/variables.tf)
gcloud config set project projecttracker-prod
gcloud services enable storage.googleapis.com
gcloud storage buckets create gs://projecttracker-prod-tfstate --location=$REGION \
  --uniform-bucket-level-access --public-access-prevention
gcloud storage buckets update gs://projecttracker-prod-tfstate --versioning
```

The state contains the generated database password and keys: only project owners should have access.

## 6. Create the cloud resources (Engineer)

```bash
cd infra/terraform
cp terraform.tfvars.example terraform.tfvars    # fill in: project, domains, SMTP, billing account
terraform init -backend-config="bucket=projecttracker-prod-tfstate"

# a) The registry first, so the first images have somewhere to go (also turns on the needed APIs)
terraform apply -target=google_artifact_registry_repository.images -target=google_project_service.apis

# b) Build and push the first images (Cloud Shell has docker)
REPO=$REGION-docker.pkg.dev/projecttracker-prod/project-tracker
gcloud auth configure-docker $REGION-docker.pkg.dev
cd ../..
docker build -t $REPO/api:initial --target api ./backend && docker push $REPO/api:initial
docker build -t $REPO/migrate:initial --target migrate ./backend && docker push $REPO/migrate:initial
docker build -t $REPO/app:initial ./app && docker push $REPO/app:initial
docker build -t $REPO/site:initial --build-arg NEXT_PUBLIC_APP_URL=https://app.projecttracker.in \
  --build-arg NEXT_PUBLIC_SITE_URL=https://projecttracker.in ./website && docker push $REPO/site:initial

# c) Everything else (takes 15–25 minutes; the database is the slow part)
cd infra/terraform
terraform apply -var image_tag=initial

# d) Create the database tables
gcloud run jobs execute pt-migrate --region $REGION --wait
```

Afterwards `terraform output` shows the IP address, the DNS records and the GitHub variables.

## 7. DNS records (Owner)

From `terraform output dns_records`, create **A records** pointing to the load balancer IP:

| Name | Type | Value |
|---|---|---|
| `app.projecttracker.in` | A | *ip_address* |
| `projecttracker.in` | A | *ip_address* |
| `www.projecttracker.in` | A | *ip_address* |

Optional but recommended, a CAA record on `projecttracker.in` limiting who may issue certificates:
`0 issue "pki.goog"` and `0 issue "letsencrypt.org"`.

Google issues the HTTPS certificate once all names resolve: 15–60 minutes, occasionally longer. Check
with `gcloud compute ssl-certificates list` until the status is `ACTIVE`.

## 8. Keyless deploys from GitHub (Owner, then Engineer)

1. GitHub → repository **Settings → Environments → New environment** named `production`.
   - **Required reviewers:** yourself (every deploy then waits for your click).
   - **Deployment branches:** `main` only.
2. Add these **environment variables** with the values from `terraform output github_variables`:
   `GCP_PROJECT_ID`, `GCP_REGION`, `GCP_WORKLOAD_IDENTITY_PROVIDER`, `GCP_DEPLOY_SERVICE_ACCOUNT`,
   `APP_DOMAIN`, `SITE_DOMAIN`. No secrets are needed: GitHub signs in to Google with short-lived tokens.
3. Merge the pull request to `main`. CI runs, then **Deploy to production** waits for your approval,
   builds, scans, migrates, rolls out, smoke-tests and rolls back by itself if something fails.

## 9. First checks (Engineer)

- `https://app.projecttracker.in/health` says `Healthy`.
- `https://projecttracker.in` shows the website; `http://` redirects to `https://`.
- Chrome DevTools → **Security** shows the key exchange `X25519MLKEM768` (post-quantum).
- securityheaders.com gives the app an A or A+.
- A sign-in code arrives within a minute and isn't in spam. In Gmail, *Show original* shows SPF, DKIM and DMARC as PASS.
- Cloud Monitoring → Alerting shows the policies, and the notification channel email was confirmed
  (Google sends a verification mail to support@projecttracker.in).

## 10. First admin account (Owner)

Open `https://app.projecttracker.in`, sign up with your own work email and your company's name. The
first person to create a workspace is its **Owner**. Then: Settings → offices and holidays, invite your
leads and team, create the first project (or open the sample and archive it later).

## 11. Legal and DPDP Act items (Owner)

Not legal advice: have a lawyer check these before you charge customers.

- **Privacy policy and terms** (in the app under Help → Privacy / Terms, and on the website): review with
  a lawyer; add the company's legal name and registered address (a registered office address is
  required, but no data-centre location needs to be published).
- **Grievance Officer:** name a person and publish their name with `support@projecttracker.in`, and answer
  complaints within the time the DPDP Rules set.
- **Data breach plan:** who decides, and how you notify the Data Protection Board and affected people
  without delay (docs/RUNBOOK.md, "Security incident").
- **Customer agreement / DPA:** customers are the data fiduciaries for their staff's data and Project
  Tracker is their processor; a short data processing agreement for paid plans helps sales.
- **Retention:** the app already deletes sign-in codes, sessions, sent emails, read notifications and old
  audit entries on a schedule (docs/PRIVACY.md); state the same periods in the privacy policy.
- **GST registration and invoicing** before the first paid plan (the app takes the payment; tax invoices are still made by you, from the payments download in the owner admin panel).

## 12. After launch (Owner + Engineer)

- Week 1: watch Cloud Armor logs for requests the OWASP rules *would* block (Network Security → Cloud
  Armor → `pt-edge` → logs). If only attacks show up, set `armor_enforce_owasp = true` and apply.
- Week 2–4: tighten DMARC to `p=quarantine`.
- When paying customers depend on it: `db_high_availability = true` (automatic database failover).
- Every quarter: try a restore into a scratch instance (docs/RUNBOOK.md, "Restore the database").

---

## Monthly cost at small scale (rough estimates, before free tiers and GST)

For a few hundred users, in one India region. Google's prices change; check the
[pricing calculator](https://cloud.google.com/products/calculator) before you budget.

| Item | Approx. per month |
|---|---|
| Cloud SQL PostgreSQL, 1 vCPU / 3.75 GB, 10 GB SSD, backups | ₹5,000–6,000 |
| ↳ with the standby for automatic failover (`db_high_availability`) | +₹5,000–6,000 |
| Cloud Run API, 1 instance always on (1 vCPU, 1 GB) | ₹4,000–4,700 |
| Cloud Run web app (1 warm instance) and website (scales to zero) | ₹500–1,000 |
| Load balancer (2 forwarding rules) + edge cache | ₹1,600–2,200 |
| Cloud Armor (policy, rules, requests) | ₹1,700–2,200 |
| Cloud KMS HSM key, Secret Manager, Artifact Registry | ₹300–900 |
| Logging and monitoring (mostly within free allowance) | ₹0–500 |
| **Google Cloud total** | **about ₹13,000–17,000** (₹18,000–23,000 with failover) |
| Email sending (SES/ZeptoMail, a few thousand emails) | under ₹500 |
| Mailbox for support@ (Workspace/Zoho, 1 user) | ₹100–150 per user |
| Domain `projecttracker.in` | about ₹800–1,000 a year |

The budget alert defaults to ₹20,000 a month (`monthly_budget`), with emails at 50%, 90% and 100%.
