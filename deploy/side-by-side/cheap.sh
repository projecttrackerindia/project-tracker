#!/usr/bin/env bash
# Brings the monthly bill down to about one small server: the earlier site stops, the database moves from Cloud SQL onto the
# server, and the server gets smaller. Backups go to a separate bucket every 6 hours and are kept 30 days.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/cheap.sh          the move. Deletes nothing. Safe to run again.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/cheap.sh finish   deletes the Cloud SQL server, which costs money until then.
#                                                                      Permanent. Only after the move, and after you have used the app.
set -euo pipefail
cd "$(dirname "$0")"
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] || { echo "Set PROJECT_ID first" >&2; exit 1; }
REGION=asia-south1; ZONE=asia-south1-a; VM=pt-app; SQL=pt-db; APP=https://app.projecttracker.in; SITE=https://projecttracker.in
BACKUPS="$PROJECT_ID-pt2-backups"; SA="pt-app@$PROJECT_ID.iam.gserviceaccount.com"
G=(gcloud --project "$PROJECT_ID" --quiet)
on() { "${G[@]}" compute ssh "$VM" --zone "$ZONE" --command "$1"; }
db() { on "sudo bash /opt/pt2/local-db.sh $1"; }
answers() { for _ in $(seq 80); do [ "$(curl -s -m 8 -o /dev/null -w '%{http_code}' "$1")" = 200 ] && return; sleep 5; done; echo "$1 does not answer." >&2; return 1; }

if [ "${1:-}" = finish ]; then
  on 'sudo test -e /opt/pt2/db-local' || { echo "The database has not moved yet. Run this script without 'finish' first." >&2; exit 1; }
  answers "$APP/health"; db backup
  "${G[@]}" storage ls "gs://$BACKUPS/earlier-site/earlier-site.dump" >/dev/null || { echo "The export of the earlier site is missing, so nothing was deleted." >&2; exit 1; }
  if "${G[@]}" sql instances describe "$SQL" >/dev/null 2>&1; then
    "${G[@]}" sql instances patch "$SQL" --no-deletion-protection >/dev/null 2>&1 || true
    "${G[@]}" sql instances delete "$SQL"
  fi
  answers "$APP/health"; echo "CHEAP: finished. Cloud SQL is gone; the app answers."; exit 0
fi

grep -q 'app.projecttracker.in' <<<"$(curl -s -m 10 "$SITE/")" || { echo "The new website is not on $SITE yet. Run SITE=on ./go-live.sh first." >&2; exit 1; }
echo "== 1/6 Backup bucket, and a last Cloud SQL backup"
"${G[@]}" storage buckets describe "gs://$BACKUPS" >/dev/null 2>&1 || "${G[@]}" storage buckets create "gs://$BACKUPS" --location "$REGION" --uniform-bucket-level-access --public-access-prevention --soft-delete-duration=7d
L=$(mktemp); echo '{"rule":[{"action":{"type":"Delete"},"condition":{"age":30,"matchesPrefix":["app/"]}}]}' > "$L"
"${G[@]}" storage buckets update "gs://$BACKUPS" --lifecycle-file="$L" >/dev/null; rm -f "$L"
# The server may add and read backups, but not overwrite or delete one: someone who breaks into it can't destroy them.
for role in objectCreator objectViewer; do "${G[@]}" storage buckets add-iam-policy-binding "gs://$BACKUPS" --member "serviceAccount:$SA" --role "roles/storage.$role" >/dev/null; done
"${G[@]}" storage buckets remove-iam-policy-binding "gs://$BACKUPS" --member "serviceAccount:$SA" --role roles/storage.objectUser >/dev/null 2>&1 || true
on 'sudo test -e /opt/pt2/db-local' || "${G[@]}" sql backups create --instance "$SQL" --description "Before moving the database"
"${G[@]}" compute scp --zone "$ZONE" docker-compose.db.yml local-db.sh on-server.sh "$VM":/tmp/
on "cd /tmp && sudo mv docker-compose.db.yml local-db.sh on-server.sh /opt/pt2/ && echo $BACKUPS | sudo tee /opt/pt2/backup-bucket >/dev/null"
if ! on 'sudo test -e /opt/pt2/db-local'; then
  echo "== 2/6 Exporting the earlier site's data and testing the copy"; db export-old
  echo "== 3/6 Moving the database (the app is off for about a minute)"; db move
fi
echo "== 4/6 First backup, then one every 6 hours"; db backup; db timer
echo "== 5/6 Stopping the earlier site"; db stop-old
echo "== 6/6 Smaller server (both addresses are off for a few minutes)"
if [ "$("${G[@]}" compute instances describe "$VM" --zone "$ZONE" --format='value(machineType.basename())')" != e2-small ]; then
  "${G[@]}" compute instances stop "$VM" --zone "$ZONE"
  "${G[@]}" compute instances set-machine-type "$VM" --zone "$ZONE" --machine-type e2-small || echo "Could not change the size; starting it as it was." >&2
  "${G[@]}" compute instances start "$VM" --zone "$ZONE"
fi
answers "$APP/health"; answers "$SITE/"
on 'free -m | head -2; sudo docker ps --format "{{.Names}} {{.Status}}"'
echo "CHEAP: moved. Both addresses answer. Use the app, then run: $0 finish"
