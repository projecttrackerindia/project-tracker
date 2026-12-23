#!/usr/bin/env bash
# Names the imported stage plans and notes after their projects ("Website: stages"), once. Tasks someone renamed or made by hand are left alone.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/name-imported.sh check   lists what would change, changes nothing
#   PROJECT_ID=your-project-id ./deploy/side-by-side/name-imported.sh run     takes a fresh backup, then renames
# Finish verify-import.sh first: it finds these tasks by their old titles.
set -euo pipefail
MODE="${1:-}"
case "$MODE" in check|run) ;; *) echo "Say check or run" >&2; exit 1;; esac
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] || { echo "Set PROJECT_ID first" >&2; exit 1; }
gcloud --project "$PROJECT_ID" --quiet compute ssh pt-app --zone asia-south1-a --command "sudo bash -s -- $MODE" <<'REMOTE'
set -euo pipefail
# This script arrives on standard input, so nothing below may read from it: hence the </dev/null.
MODE=$1; NEW=/opt/pt2; API=pt2-pt2-api-1; JOB=pt2-name-imported
IMAGE=$(docker inspect "$API" --format '{{.Config.Image}}' </dev/null)
NETWORK=$(sed -n 's/^SITE_NETWORK=//p' "$NEW/.env")
# A release without the command would ignore the words and start a second web app instead.
found=$(docker cp "$API:/app/ProjectTracker.Api.dll" - </dev/null | tr -d '\0' | grep -ac 'name-imported' || true)
[ "${found:-0}" -gt 0 ] || { echo "The running release can't do this yet. Deploy the new one first." >&2; exit 1; }
if [ "$MODE" = run ]; then bash "$NEW/local-db.sh" backup </dev/null; fi # stops here if it fails
trap 'docker rm -f "$JOB" >/dev/null 2>&1 || true' EXIT
docker rm -f "$JOB" >/dev/null 2>&1 </dev/null || true
timeout 300 docker run --rm --name "$JOB" --network "$NETWORK" --env-file "$NEW/api.env" -e Workers__Enabled=false \
  --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges:true --memory 400m --log-driver none "$IMAGE" name-imported "$MODE" </dev/null
REMOTE
