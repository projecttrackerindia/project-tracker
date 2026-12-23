#!/usr/bin/env bash
# Permanently deletes leftovers from the Google Cloud project, by exact name. Without "delete" it only shows what it would remove.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/clean-account.sh [delete]
# Kept on purpose: both databases and their backups, the earlier site's files, the "documents" bucket with the keys that may be needed
# to read it (DATA_KEY, SECRET_KEY), the Claude, Razorpay and email keys, the Android signing keys, and the earlier site's last release.
set -euo pipefail
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] || { echo "Set PROJECT_ID first" >&2; exit 1; }
REGION=asia-south1; ZONE=asia-south1-a; MODE="${1:-show}"
G=(gcloud --project "$PROJECT_ID" --quiet)
run() { if [ "$MODE" = delete ]; then "$@" >/dev/null 2>&1 && echo "  deleted" || echo "  FAILED: ${*: -2}"; fi; }
SECRETS=(ADMIN_EMAIL ADMIN_PASSWORD DATABASE_URL DOKKO_AI_MODEL FIREBASE_APP_ID FIREBASE_PROJECT_ID FIREBASE_WEB_API_KEY GEMINI_API_KEY
  GOOGLE_MAPS_SERVER_KEY REVERSE_SMS_SECRET S3_ACCESS_KEY S3_SECRET_KEY VAPID_PRIVATE_KEY VAPID_SUBJECT)
KEEP=$("${G[@]}" compute ssh pt-app --zone "$ZONE" --command "sudo docker ps -a --format '{{.Image}}'; sudo docker images --format '{{.Repository}}:{{.Tag}}' | grep '/pt/pt2-'" | tr -d '\r')
grep -q '/pt/pt2-api:' <<<"$KEEP" && grep -q '/pt/api:' <<<"$KEEP" || { echo "Could not read which releases are in use, so nothing was removed." >&2; exit 1; }

echo "== TheHealthTracker images"
if "${G[@]}" artifacts repositories describe tht --location "$REGION" >/dev/null 2>&1; then echo "store tht"; run "${G[@]}" artifacts repositories delete tht --location "$REGION"; fi
echo "== TheHealthTracker keys"
have=$("${G[@]}" secrets list --format='value(name.basename())')
for s in "${SECRETS[@]}"; do grep -qx "$s" <<<"$have" || continue; echo "$s"; run "${G[@]}" secrets delete "$s"; done
echo "== Old releases (kept: every version that is on the server now)"
"${G[@]}" artifacts docker images list "$REGION-docker.pkg.dev/$PROJECT_ID/pt" --include-tags --format='csv[no-heading](package,version,tags.list(separator=" "))' 2>/dev/null |
while IFS=, read -r package digest tags; do
  tags=${tags//\"/}; used=
  for t in $tags; do if grep -qx "$package:$t" <<<"$KEEP"; then used=1; fi; done
  # Untagged entries can be parts of a kept image; the registry refuses to delete those.
  [ -z "$used" ] || continue
  [ -n "$tags" ] || continue
  echo "${package##*/}: $tags"; run "${G[@]}" artifacts docker images delete "$package@$digest" --delete-tags </dev/null
done
echo "== Old build files"
B="gs://${PROJECT_ID}_cloudbuild"
"${G[@]}" storage du -s --readable-sizes "$B/source" 2>/dev/null || true
if [ "$MODE" = delete ]; then
  "${G[@]}" storage rm -r "$B/source/**" >/dev/null 2>&1 && echo "  deleted" || echo "  FAILED"
  L=$(mktemp); echo '{"rule":[{"action":{"type":"Delete"},"condition":{"age":7}}]}' > "$L" # new ones go after a week
  "${G[@]}" storage buckets update "$B" --lifecycle-file="$L" >/dev/null 2>&1 && echo "  build files now expire after 7 days"; rm -f "$L"
fi
echo "CLEAN: $MODE finished"
