#!/usr/bin/env bash
# Brings the earlier site's workspaces into the new app, once. A workspace that is already there is skipped, so running it again is safe.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/import-earlier.sh check   tries everything, keeps nothing, and says what would come over
#   PROJECT_ID=your-project-id ./deploy/side-by-side/import-earlier.sh run     takes a fresh backup, then imports. Nobody gets an email.
set -euo pipefail
MODE="${1:-}"
case "$MODE" in check|run) ;; *) echo "Say check or run" >&2; exit 1;; esac
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] || { echo "Set PROJECT_ID first" >&2; exit 1; }
gcloud --project "$PROJECT_ID" --quiet compute ssh pt-app --zone asia-south1-a --command "sudo bash -s -- $MODE" <<'REMOTE'
set -euo pipefail
# This script arrives on standard input, so nothing below may read from it: hence the </dev/null.
MODE=$1; NEW=/opt/pt2; D=$NEW/dumps/earlier-site.dump; DB=pt2-pt2-db-1; API=pt2-pt2-api-1; JOB=pt2-import-earlier
[ -e "$NEW/db-local" ] || { echo "The database is not on this server yet. Run cheap.sh first." >&2; exit 1; }
IMAGE=$(docker inspect "$API" --format '{{.Config.Image}}' </dev/null)
NETWORK=$(sed -n 's/^SITE_NETWORK=//p' "$NEW/.env")
# A release without the importer would ignore the words and start a second web app instead.
found=$(docker cp "$API:/app/ProjectTracker.Api.dll" - </dev/null | tr -d '\0' | grep -ac 'import-earlier' || true)
[ "${found:-0}" -gt 0 ] || { echo "The running release can't import yet. Deploy the new one first." >&2; exit 1; }

if [ "$MODE" = run ]; then bash "$NEW/local-db.sh" backup </dev/null; fi # stops here if it fails

sql() { docker exec "$DB" psql -U pt2 -d "$1" -v ON_ERROR_STOP=1 -Atc "$2" </dev/null; }
loaded() { [ "$(sql "$1" 'select (select count(*) from "Users") > 0 and (select count(*) from "WorkItems") > 0 and (select count(*) from "ChatMessages") >= 0' 2>/dev/null || true)" = t ]; }
if ! loaded earlier; then
  echo "Loading the earlier site's saved copy."
  [ -s "$D" ] || gcloud storage cp --quiet "gs://$(cat "$NEW/backup-bucket")/earlier-site/earlier-site.dump" "$D" </dev/null
  # Under another name until it is complete, so a load that was cut off is never mistaken for the whole copy.
  docker exec "$DB" dropdb -U pt2 --if-exists --force earlier_loading </dev/null
  docker exec "$DB" createdb -U pt2 earlier_loading </dev/null
  docker exec -i "$DB" pg_restore -U pt2 -d earlier_loading --no-owner --no-privileges < "$D" || echo "Some parts were refused; checking what matters."
  loaded earlier_loading || { echo "The earlier site's copy did not load, so nothing was imported." >&2; exit 1; }
  docker exec "$DB" dropdb -U pt2 --if-exists --force earlier </dev/null
  sql postgres 'alter database earlier_loading rename to earlier' >/dev/null
fi

# The release that is live now, once, with its own settings and keys, but none of its background work.
trap 'docker rm -f "$JOB" >/dev/null 2>&1 || true' EXIT
docker rm -f "$JOB" >/dev/null 2>&1 </dev/null || true
status=0
timeout 900 docker run --rm --name "$JOB" --network "$NETWORK" --env-file "$NEW/api.env" -e Workers__Enabled=false -e EarlierDatabase=earlier \
  --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges:true --memory 400m --log-driver none "$IMAGE" import-earlier "$MODE" </dev/null || status=$?
if [ "$status" != 0 ]; then echo "The $MODE had problems (code $status). Workspaces reported as FAILED were not written; the others are complete." >&2; exit "$status"; fi
REMOTE
