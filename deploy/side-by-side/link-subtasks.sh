#!/usr/bin/env bash
# Once, after the import from the earlier site: turns "Part of: KEY-7 Title" in the text of a task into a real sub-task,
# only where the key and the title still match exactly. Running it again is safe: it finds nothing left to do.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/link-subtasks.sh check   changes nothing, and says what would be linked
#   PROJECT_ID=your-project-id ./deploy/side-by-side/link-subtasks.sh run     takes a fresh backup, then links them. Nobody gets an email.
set -euo pipefail
MODE="${1:-}"
case "$MODE" in check|run) ;; *) echo "Say check or run" >&2; exit 1;; esac
# shellcheck source=cloud.sh
. "$(dirname "${BASH_SOURCE[0]}")/cloud.sh"
on_vm "sudo bash -s -- $MODE" <<'REMOTE'
set -euo pipefail
# This script arrives on standard input, so nothing below may read from it: hence the </dev/null.
MODE=$1; NEW=/opt/pt2; API=pt2-pt2-api-1; JOB=pt2-link-subtasks
[ -e "$NEW/db-local" ] || { echo "The database is not on this server yet. Run cheap.sh first." >&2; exit 1; }
# A release without this command would ignore the words and start a second web app instead.
found=$(docker cp "$API:/app/ProjectTracker.Api.dll" - </dev/null | tr -d '\0' | grep -ac 'link-subtasks' || true)
[ "${found:-0}" -gt 0 ] || { echo "The running release can't do this yet. Deploy the new one first." >&2; exit 1; }
if [ "$MODE" = run ]; then bash "$NEW/local-db.sh" backup </dev/null; fi # stops here if it fails
status=0
bash "$NEW/on-server.sh" job "$JOB" 300 link-subtasks "$MODE" </dev/null || status=$?
if [ "$status" != 0 ]; then echo "The $MODE had problems (code $status). Workspaces reported as FAILED were not changed; the others are complete." >&2; exit "$status"; fi
REMOTE
