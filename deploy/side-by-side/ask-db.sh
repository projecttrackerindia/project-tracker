#!/usr/bin/env bash
# Runs one read-only question against the live database, from a file, and prints the answer. Usage: PROJECT_ID=… ./ask-db.sh question.sql
set -euo pipefail
{ echo 'set default_transaction_read_only = on;'; cat "$1"; } | gcloud --project "${PROJECT_ID:?}" --quiet compute ssh pt-app --zone asia-south1-a \
  --command 'sudo docker exec -i pt2-pt2-db-1 psql -U pt2 -d project_tracker -At -F " | "' 2>/dev/null
