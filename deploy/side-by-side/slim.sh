#!/usr/bin/env bash
# Lowers the monthly Google Cloud bill once the new website is live. Deletes nothing; "undo" puts everything back.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/slim.sh          stop the earlier site, use a smaller database and server
#   PROJECT_ID=your-project-id ./deploy/side-by-side/slim.sh undo
# The new app is offline for a few minutes while the database and the server change size.
set -euo pipefail
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] || { echo "Set PROJECT_ID first" >&2; exit 1; }
ZONE=asia-south1-a; VM=pt-app; SQL=pt-db; APP=https://app.projecttracker.in; SITE=https://projecttracker.in
G=(gcloud --project "$PROJECT_ID" --quiet)
on() { "${G[@]}" compute ssh "$VM" --zone "$ZONE" --command "$1"; }
answers() { for _ in $(seq 60); do [ "$(curl -s -m 8 -o /dev/null -w '%{http_code}' "$1")" = 200 ] && return; sleep 5; done; echo "$1 does not answer." >&2; return 1; }
resize() { # <type>
  [ "$("${G[@]}" compute instances describe "$VM" --zone "$ZONE" --format='value(machineType.basename())')" != "$1" ] || return 0
  "${G[@]}" compute instances stop "$VM" --zone "$ZONE"
  "${G[@]}" compute instances set-machine-type "$VM" --zone "$ZONE" --machine-type "$1" || echo "Could not change the size; starting it as it was." >&2
  "${G[@]}" compute instances start "$VM" --zone "$ZONE"
}
if [ "${1:-}" = undo ]; then
  resize e2-medium; "${G[@]}" sql instances patch "$SQL" --tier db-g1-small; answers "$APP/health"
  on 'cd /opt/pt && sudo docker compose up -d'; echo "Back as before. To give the earlier site its address back: SITE=off ./go-live.sh"; exit 0
fi
grep -q 'app.projecttracker.in' <<<"$(curl -s -m 10 "$SITE/")" || { echo "The new website is not on $SITE yet. Run SITE=on ./go-live.sh first." >&2; exit 1; }
echo "== 1/4 Database backup"; "${G[@]}" sql backups create --instance "$SQL" --description "Before slimming down"
echo "== 2/4 Stopping the earlier site (its data stays)"; on 'cd /opt/pt && sudo docker compose stop web api meetbot redis'
echo "== 3/4 Smaller database"; "${G[@]}" sql instances patch "$SQL" --tier db-f1-micro
echo "== 4/4 Smaller server"; resize e2-small
answers "$APP/health"; answers "$SITE/"
on 'free -m | head -2; sudo docker ps --format "{{.Names}} {{.Status}}"'
echo "SLIM: done. Both addresses answer."
