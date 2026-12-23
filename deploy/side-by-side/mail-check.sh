#!/usr/bin/env bash
# Read only: were the new app's latest emails sent? Shows the time, the receiving domain, tries and the error. Never an address or a code.
set -uo pipefail
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null)}"
gcloud --project "$PROJECT_ID" --quiet compute ssh pt-app --zone asia-south1-a --command 'sudo bash -s' <<'REMOTE'
f=/opt/pt2/api.env
echo "Server: $(grep -h '^Smtp__Host=' $f | cut -d= -f2-):$(grep -h '^Smtp__Port=' $f | cut -d= -f2-)  From: $(grep -h '^Smtp__From=' $f | cut -d= -f2-)  Password length: $(grep -h '^Smtp__Password=' $f | cut -d= -f2- | tr -d "'\n" | wc -c)"
c=$(grep -h '^ConnectionStrings__Default=' $f | cut -d= -f2-)
export PGPASSWORD="$(tr ';' '\n' <<<"$c" | grep '^Password=' | cut -d= -f2-)" PGOPTIONS='-c default_transaction_read_only=on'
net=$(grep '^SITE_NETWORK=' /opt/pt2/.env | cut -d= -f2-)
docker run --rm -i --network "$net" -e PGPASSWORD -e PGOPTIONS mirror.gcr.io/library/postgres:18-alpine psql -h cloudsql -U pt2 -d project_tracker <<'SQL' 2>&1 | grep -v "^Unable\|Pull\|Digest\|Status\|complete$"
select to_char("CreatedAt" at time zone 'Asia/Kolkata','HH24:MI:SS') asked, to_char("SentAt" at time zone 'Asia/Kolkata','HH24:MI:SS') sent, split_part("To",'@',2) to_domain, "Attempts" tries, left("LastError",160) error from "OutboxEmails" order by "CreatedAt" desc limit 8;
SQL
REMOTE
