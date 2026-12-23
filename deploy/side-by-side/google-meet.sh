#!/usr/bin/env bash
# Prepares one-press Google Meet calls: gives the new app a Google client and switches the Meet API on.
# It reuses the client the earlier site already has; without one it takes the Secret Manager secrets
# meet-client-id and meet-client-secret. Their values are never printed. Safe to run again.
#
#   In Google Cloud Shell, after go-live.sh:   PROJECT_ID=your-project-id ./deploy/side-by-side/google-meet.sh
#   Then follow google-meet.md (next to this file) for the clicks in Google's console.
set -euo pipefail
cd "$(dirname "$0")"
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] && [ "$PROJECT_ID" != "(unset)" ] || { echo "Set PROJECT_ID first, e.g. PROJECT_ID=my-project $0" >&2; exit 1; }
ZONE=asia-south1-a; VM=pt-app; HOST="${HOST:-app.projecttracker.in}"
G=(gcloud --project "$PROJECT_ID" --quiet)
secret() { "${G[@]}" secrets versions access latest --secret "$1" 2>/dev/null || true; }

echo "== 1/2 Giving the app its Google client"
"${G[@]}" compute scp --zone "$ZONE" on-server.sh "$VM":/tmp/
OUT=$({ printf 'Google__ClientId=%s\n' "$(secret meet-client-id)"; printf 'Google__ClientSecret=%s\n' "$(secret meet-client-secret)"; } |
  "${G[@]}" compute ssh "$VM" --zone "$ZONE" --command 'sudo test -s /opt/pt2/api.env || { echo "Run go-live.sh first." >&2; exit 1; }; sudo mv /tmp/on-server.sh /opt/pt2/ && sudo bash /opt/pt2/on-server.sh meet' | tr -d '\r')
grep -v '^CLIENT ' <<<"$OUT" || true
read -r _ NUMBER TAIL < <(grep '^CLIENT ' <<<"$OUT")

echo "== 2/2 Switching on the Google Meet API"
# It has to be on in the project the client belongs to, which may not be the one the server runs in.
gcloud --quiet services enable meet.googleapis.com --project "$NUMBER" ||
  echo "Could not switch it on from here. Sign in as the owner of Google project $NUMBER and enable it: https://console.cloud.google.com/apis/library/meet.googleapis.com?project=$NUMBER" >&2

cat <<TEXT

Last steps, in the browser (details in google-meet.md):
  1. Open https://console.cloud.google.com/auth/clients?project=$NUMBER
     and the client whose ID starts with $NUMBER- and ends with $TAIL.apps.googleusercontent.com
     Under "Authorised redirect URIs" add:  https://$HOST/meet/connected
  2. Under Audience, the status must be "In production".
  3. In the app: Owner admin panel > Controls > Google Meet calls > Connect Google, then Test.
TEXT
