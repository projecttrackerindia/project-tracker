# Runbook

How to run Project Tracker in production day to day. First-time setup is in [GO-LIVE.md](GO-LIVE.md).

Commands run in Google Cloud Shell from the repository root, with:

```bash
gcloud config set project <project-id>
REGION=$(sed -n '/variable "region"/,/}/s/.*default *= *"\(.*\)"/\1/p' infra/terraform/variables.tf)
```

| Thing | Name |
|---|---|
| API, web app, website | Cloud Run services `pt-api`, `pt-app`, `pt-site` |
| Database migrations | Cloud Run job `pt-migrate` |
| Database | Cloud SQL `project-tracker-db`, database `project_tracker`, user `pt_api` (private IP only) |
| Encryption key | Cloud KMS `project-tracker / workspace-data-keys` |
| Secrets | Secret Manager `pt-*` |
| Edge | Load balancer `pt-https`, Cloud Armor policy `pt-edge`, certificate `pt-cert-*` |
| Alerts | Cloud Monitoring → Alerting; emails to `alert_email` (support@projecttracker.in) |

---

## The one server that runs today

The rest of this page is about the bigger setup in `infra/terraform`. For the server set up by `deploy/side-by-side`:

- **Logs:** Logs Explorer, `logName:"gcplogs-docker-driver"`. Web requests: `jsonPayload.message:"handled request"`. Backups and restore tests: log name `pt2-backup`.
- **Restore a backup:** GO-LIVE.md, "Keeping the bill small". Test one now: `sudo bash /opt/pt2/local-db.sh restore-test`.
- **Once, keep logs long enough** (CERT-In asks for 180 days; the DPDP Rules for one year from May 2027). `REGION` as above. About one US cent per GB a month:

  ```bash
  gcloud logging buckets create pt-logs --location=$REGION --retention-days=400
  gcloud logging sinks update _Default logging.googleapis.com/projects/<project-id>/locations/$REGION/buckets/pt-logs
  ```
- **Once, alerts** (free now): Monitoring > Uptime checks for `https://app.projecttracker.in/health` and `https://projecttracker.in`, and
  log-based alerts to support@projecttracker.in for `logName:"pt2-backup" severity>=ERROR` and for many answers with status 401 or 429.
- **The daily check:** log name `pt2-daily`, one line a day; an email comes only when something is wrong. By hand: `sudo bash /opt/pt2/daily-check.sh show`.
- **After restoring a backup:** `sudo bash /opt/pt2/local-db.sh roles` gives the API's login its rights again.
- **Firewall rules** (connection limits, metadata server): `sudo bash /opt/pt2/firewall.sh off` takes them away, `on` puts them back.
- **Break-in on the server:** take a snapshot of its disk first (evidence), then close it off with the firewall. Then replace what it could read:
  every value in `/opt/pt2/api.env`, the database password, and the keys in Secret Manager. Follow "Security incident" below.

### Go back to a release from before the limited database login

A release that doesn't start goes back by itself. To go back by hand to a commit older than `firewall.sh`: on the server run the two lines below, then in
Cloud Shell check out that commit and run its `go-live.sh`. The app is off for about 20 seconds. No data is touched.

```bash
sudo systemctl disable --now pt2-firewall.service; sudo bash /opt/pt2/firewall.sh off
sudo bash -c 'cd /opt/pt2 && grep ^Conn owner.env | bash on-server.sh extras'     # the owner's database login again
```

### Close SSH to the internet

Everything below is in Cloud Shell. `P` is the project ID. The scripts look up where the server is; here: `Z=$(gcloud compute instances list --project $P --filter=name=pt-app --format='value(zone.basename())')`.

1. Open the way through Google's tunnel, and try it. This changes nothing for the normal way:

   ```bash
   gcloud services enable iap.googleapis.com --project $P
   gcloud compute firewall-rules create pt-ssh-iap --project $P --network default --allow tcp:22 --source-ranges 35.235.240.0/20 --target-tags pt-web
   gcloud projects add-iam-policy-binding $P --member "user:$(gcloud config get-value account)" --role roles/iap.tunnelResourceAccessor --condition None
   gcloud compute ssh pt-app --project $P --zone $Z --tunnel-through-iap --command true && echo WORKS
   ```
2. Only after WORKS: let the scripts use it (`echo on > ~/.pt-iap`), then see which rules open port 22 to everyone and switch those off:

   ```bash
   gcloud compute firewall-rules list --project $P --filter 'sourceRanges:0.0.0.0/0' --format 'table(name,allowed[].map().firewall_rule().list(),disabled)'
   gcloud compute firewall-rules update default-allow-ssh --project $P --disabled
   ```
   Other servers in the project on that rule lose direct SSH too.
3. Back: `gcloud compute firewall-rules update default-allow-ssh --project $P --no-disabled` and `rm ~/.pt-iap`.

### Stop the earlier site's releases from reaching the server

The earlier site's GitHub workflows may sign in to Google as `pt-deploy`. Look first: `gcloud iam workload-identity-pools list --location global --project $P`.

```bash
gcloud iam workload-identity-pools update github --location global --project $P --disabled      # back: --no-disabled
gcloud iam service-accounts disable pt-deploy@$P.iam.gserviceaccount.com --project $P            # back: enable
for w in $(gh workflow list -R <owner>/<repo> --json name,path -q '.[] | select(.path|test("deploy|release|rollback|staging|restore-test")) | .path'); do gh workflow disable $(basename $w) -R <owner>/<repo>; done   # back: gh workflow enable
```
The same for the pool `github-staging` if the list shows it.

### Roles the server no longer needs

Look first. A role may only go when its use is really gone:

```bash
SA=serviceAccount:pt-app@$P.iam.gserviceaccount.com
gcloud projects get-iam-policy $P --flatten bindings --filter "bindings.members:$SA" --format 'value(bindings.role)'
gcloud sql instances list --project $P                      # must be empty before the next line
gcloud projects remove-iam-policy-binding $P --member $SA --role roles/cloudsql.client --condition None
gcloud projects remove-iam-policy-binding $P --member $SA --role roles/aiplatform.user --condition None   # only the earlier site used it
gcloud storage hmac list --project $P --service-account pt-app@$P.iam.gserviceaccount.com                 # the earlier site's file key; ACTIVE ones work from anywhere
gcloud storage hmac update <access-id> --deactivate --project $P                                          # back: --activate
# backups: add and read, not delete
for r in objectCreator objectViewer; do gcloud storage buckets add-iam-policy-binding gs://$P-pt2-backups --member $SA --role roles/storage.$r; done
gcloud storage buckets remove-iam-policy-binding gs://$P-pt2-backups --member $SA --role roles/storage.objectUser
```
To go back, use `add-iam-policy-binding` with the same role. Keep `artifactregistry.reader`, `logging.logWriter` and `monitoring.metricWriter`, the key's
`cryptoKeyEncrypterDecrypter`, `objectUser` on the files bucket, and `run.invoker` on the scanner.

## Deploy

Normal path: merge to `main` → CI passes → **Deploy to production** waits for approval in GitHub
(Actions tab) → approve. The workflow:

1. builds the images and stops if a scan finds a critical vulnerability with a fix available;
2. runs `pt-migrate` (EF Core migrations), and stops if it fails, before users see any change;
3. rolls out `pt-api`, `pt-app` and `pt-site` with the new images; settings stay as Terraform set them;
4. checks `/health`, the app and the website through the real domains, and the CSP header;
5. on failure after step 3, moves traffic back to the previous revisions by itself.

To redeploy a commit by hand: Actions → Deploy to production → *Run workflow*.

**Migrations must be backward compatible:** the old API keeps running while the migration runs, and a
rollback doesn't undo the schema. Add columns and tables in one release; remove or rename them in a later
one, after nothing uses them.

## Roll back

The deploy does this automatically when its smoke test fails. By hand (e.g. a bug found later):

```bash
gcloud run revisions list --service pt-api --region $REGION --limit 5   # newest first
gcloud run services update-traffic pt-api --region $REGION --to-revisions <previous-revision>=100
# same for pt-app / pt-site if needed
```

Traffic stays pinned to that revision until the next deploy, which moves it back to the latest.
If the bad release also ran a migration, check whether the old revision works with the new schema
(it should, see above); if not, restore the database (below) only as a last resort.

## Settings changes

Environment variables, secrets, scaling and sizes live in `infra/terraform` (`terraform.tfvars` for your
values). Change them there and `terraform apply`; never edit them in the console, Terraform would undo it.
Deploys only change images.

Settings worth knowing:

- `Network__ForwardLimit = 2` on the API: it trusts two `X-Forwarded-For` hops (the load balancer and
  Cloud Run's front end) when working out a visitor's IP for rate limits. Change it only if the network path
  changes (e.g. another proxy in front), or every visitor may share one limit or be able to spoof their IP.
- Request bodies: the API caps them at 2 MB (8 MB for CSV import). Nothing in front of it is lower.
- The API refuses to start in production if the JWT key is under 64 bytes, the sign-in code pepper under
  32 bytes, the public URL isn't https, or allowed origins aren't https / contain `*`. Terraform's
  generated values meet these; a startup failure in the logs saying "Not safe for production" names the problem.

## Restore the database

Backups: daily (kept `db_backup_retention_days`, 14 by default) plus point-in-time recovery for the last 7
days. All stay in the same India region.

**Get back some deleted data (safe, nothing live changes):**

```bash
# a copy of the database as it was at a moment (UTC)
gcloud sql instances clone project-tracker-db pt-restore-check --point-in-time=2026-12-20T10:30:00Z
```

Export what you need (works with private-IP instances), then delete the copy:

```bash
gcloud sql export sql pt-restore-check gs://<project-id>-tfstate/restore/check.sql --database=project_tracker --table='"Tasks"'
gcloud sql instances delete pt-restore-check
```

Copy rows back with care (or ask the engineer to write a one-off script). Personal data in the copy is still encrypted with the
workspace keys; it needs the same KMS key to read.

**Whole database back to last night (overwrites live data, everyone loses later changes):**

```bash
gcloud sql backups list --instance project-tracker-db
gcloud sql backups restore <backup-id> --restore-instance=project-tracker-db
```

**Whole database back to an exact minute:** clone as above (call it `project-tracker-db-2`), then point the
app at it: put the new private IP and server CA into the secrets `pt-db-connection` and `pt-db-server-ca`
(`gcloud secrets versions add`), restart the API (below), and afterwards update Terraform (`terraform state rm`
the old instance and `terraform import` the new one, or rename) so it matches.

Practise a restore into `pt-restore-check` every quarter.

## Rotate secrets and keys

After a secret changes, start a new API revision so it reads the latest version:

```bash
gcloud run services update pt-api --region $REGION --update-labels=restarted=$(date +%s)
```

| What | How | Effect |
|---|---|---|
| JWT signing key | `terraform apply -replace=random_bytes.jwt`, then restart | Access tokens stop working; people may have to sign in again |
| Sign-in code pepper | `terraform apply -replace=random_bytes.pepper`, then restart | Codes already emailed stop working |
| Database password | `terraform apply -replace=random_password.db`, then restart (quiet hours) | A minute of errors between the two steps |
| SMTP password | new value in `terraform.tfvars`, `terraform apply`, restart | None |
| WhatsApp token | same as SMTP | None |
| KMS key | Rotates itself every 90 days. Early: `gcloud kms keys versions create --key workspace-data-keys --keyring project-tracker --location $REGION` | None. **Never destroy old key versions**: older workspace keys are wrapped with them |

If a secret may have leaked, rotate it first, then follow "Security incident".

## Database

- Alerts fire at 80% CPU or disk, 90% memory for 10 minutes.
- More capacity: raise `db_tier` (e.g. `db-custom-2-7680`) or `db_disk_gb` in `terraform.tfvars`, apply.
  A tier change restarts the database (about a minute); do it in quiet hours.
- Automatic failover: `db_high_availability = true`.
- Maintenance runs Sunday night (2:30 AM Monday India time) on the stable track.

## More API capacity

One instance (1 vCPU, 1 GB, 250 concurrent requests) serves a few thousand people. First raise
`api_cpu`/`api_memory`. Running several instances needs `redis_enabled = true` (live chat) and moving the
background jobs (weekly report, reminders, email outbox) to Cloud Run Jobs so they don't run twice; Terraform
refuses `api_max_instances > 1` without Redis. Note: Redis is reached over the private network without TLS
(the app doesn't trust Memorystore's private CA yet); enable TLS together with that app change.

## Where things are

- **Logs:** Logs Explorer. API: `resource.type="cloud_run_revision" resource.labels.service_name="pt-api"`
  (JSON lines; filter on `severity>=ERROR`). Requests at the edge: `resource.type="http_load_balancer"`.
  Cloud Armor decisions: add `jsonPayload.enforcedSecurityPolicy.outcome="DENY"`. Encryption key use: Cloud KMS
  audit logs. Logs are kept `log_retention_days` (30 by default). The app is built not to log message text or
  sign-in codes, and the database doesn't log query parameters.
- **Alerts:** Monitoring → Alerting: site down (from 2+ regions), API 5xx, API slow (95th percentile, live
  chat excluded), database CPU/disk/memory, budget.
- **Uptime:** Monitoring → Uptime checks (app `/health`, website `/`).
- **Deploy history:** GitHub Actions → Deploy to production; Cloud Run → service → Revisions.

## Incident

1. **Acknowledge** the alert email; note the time.
2. **Is it a deploy?** If it started right after one, roll back (above) first, investigate after.
3. **Look:** Cloud Run → `pt-api` → Logs/Metrics; Cloud SQL → instance → overview (CPU, connections, disk);
   Cloud Armor logs if many 429/403s (an office behind one IP can hit `armor_requests_per_minute`).
4. **Common fixes:**
   - Database disk full → raise `db_disk_gb` (it also auto-grows) and apply.
   - API out of memory or CPU → raise `api_memory` / `api_cpu`.
   - Sign-in emails not arriving → the sending service's dashboard (bounces, sandbox, suspended); the
     outbox retries by itself.
   - Certificate errors after adding a domain → the new name's DNS isn't pointing at the IP yet.
5. **Tell customers** if it lasts more than a few minutes (email from support@projecttracker.in).
6. **Write up** what happened, why and what changes, within a week.

## Security incident

1. Contain: rotate any exposed secret (above); remove a compromised user (Settings → Team) — their sessions end.
2. Preserve evidence: don't delete logs; export relevant logs to a bucket.
3. Assess what personal data was affected, using the in-app audit log and KMS audit logs.
4. **Within 6 hours of noticing it, report to CERT-In** (incident@cert-in.org.in; check the form and address on cert-in.org.in). Send what
   is known; the rest can follow. Keep the names of the people who decide and who write the report next to this page.
5. Under the DPDP Act, notify the Data Protection Board of India and the affected customers without delay,
   with a detailed report to the Board within 72 hours (this part of the Rules applies from 13 May 2027). For staff data the customer is
   the one who must notify, so tell the customer at once. The Grievance Officer coordinates.
6. Fix the cause, then write it up.
