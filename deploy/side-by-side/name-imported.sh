#!/usr/bin/env bash
# Names the imported stage plans and notes after their projects ("Website: stages"), once. Tasks someone renamed or made by hand are left alone.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/name-imported.sh check   lists what would change, changes nothing
#   PROJECT_ID=your-project-id ./deploy/side-by-side/name-imported.sh run     takes a fresh backup, then renames
# Finish verify-import.sh first: it finds these tasks by their old titles.
set -euo pipefail
MODE="${1:-}"
case "$MODE" in check|run) ;; *) echo "Say check or run" >&2; exit 1;; esac
# shellcheck source=cloud.sh
. "$(dirname "${BASH_SOURCE[0]}")/cloud.sh"
on_vm "sudo bash -s -- $MODE" <<'REMOTE'
set -euo pipefail
# This script arrives on standard input, so nothing below may read from it: hence the </dev/null.
MODE=$1; NEW=/opt/pt2; API=pt2-pt2-api-1; JOB=pt2-name-imported
# A release without the command would ignore the words and start a second web app instead.
found=$(docker cp "$API:/app/ProjectTracker.Api.dll" - </dev/null | tr -d '\0' | grep -ac 'name-imported' || true)
[ "${found:-0}" -gt 0 ] || { echo "The running release can't do this yet. Deploy the new one first." >&2; exit 1; }
if [ "$MODE" = run ]; then bash "$NEW/local-db.sh" backup </dev/null; fi # stops here if it fails
bash "$NEW/on-server.sh" job "$JOB" 300 name-imported "$MODE" </dev/null
REMOTE
