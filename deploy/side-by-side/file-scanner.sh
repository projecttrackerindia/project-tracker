#!/usr/bin/env bash
# Sets up the virus check for uploaded files: ClamAV in its own Cloud Run service that sleeps when nobody needs it.
# Private: only the app's own server may call it. It keeps no file and is never told a file's name.
# Safe to run again (that is also how you update it).
#
#   In Google Cloud Shell, after go-live.sh:
#     PROJECT_ID=your-project-id ./deploy/side-by-side/file-scanner.sh          set up, or update
#     PROJECT_ID=your-project-id ./deploy/side-by-side/file-scanner.sh test     only the self-test
#     PROJECT_ID=your-project-id ./deploy/side-by-side/file-scanner.sh off      stop using it and remove it
#   Option: EVERY=day   fetch new virus signatures every night instead of every Sunday night
set -euo pipefail
cd "$(dirname "$0")"
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] && [ "$PROJECT_ID" != "(unset)" ] || { echo "Set PROJECT_ID first, e.g. PROJECT_ID=my-project $0" >&2; exit 1; }
REGION=asia-south1; ZONE=asia-south1-a; VM=pt-app; NAME=pt-file-scanner; JOB=pt-file-scanner-signatures
IMAGE="$REGION-docker.pkg.dev/$PROJECT_ID/pt-scanner/scanner"; BUCKET="$PROJECT_ID-pt2-scanner"
at="@$PROJECT_ID.iam.gserviceaccount.com"; APP_SA="pt-app$at"; RUN_SA="pt-scanner$at"; BUILD_SA="pt-scanner-build$at"
case "${EVERY:-week}" in day) CRON="20 2 * * *";; week) CRON="20 2 * * 0";; *) echo "EVERY must be day or week." >&2; exit 1;; esac
G=(gcloud --project "$PROJECT_ID" --quiet)
on_server() { "${G[@]}" compute ssh "$VM" --zone "$ZONE" --command "sudo bash /opt/pt2/on-server.sh $1"; }
upload() {
  "${G[@]}" compute scp --zone "$ZONE" on-server.sh "$VM":/tmp/
  "${G[@]}" compute ssh "$VM" --zone "$ZONE" --command 'sudo test -s /opt/pt2/api.env || { echo "Run go-live.sh first." >&2; exit 1; }; sudo mv /tmp/on-server.sh /opt/pt2/'
}
again() { # Google needs up to a minute or two before new accounts and permissions work everywhere
  local n
  for n in 1 2 3 4 5 6; do "$@" && return; echo "Not yet (try $n of 6)..." >&2; sleep 20; done
  return 1
}

case "${1:-}" in
  test) upload; on_server scanner-test </dev/null; exit;;
  off)
    upload; echo "Files__ScannerUrl=" | on_server scanner
    "${G[@]}" scheduler jobs delete "$JOB" --location "$REGION" || true
    "${G[@]}" run services delete "$NAME" --region "$REGION" || true
    echo "The virus check is off. Files are still checked by the app's own rules."; exit;;
  "") ;;
  *) echo "Unknown option: $1" >&2; exit 1;;
esac

echo "== 1/6 Services, and two accounts that can do only their own job"
upload # first, so nothing is made when the app isn't live yet
"${G[@]}" services enable run.googleapis.com cloudbuild.googleapis.com cloudscheduler.googleapis.com artifactregistry.googleapis.com
for sa in pt-scanner:"File scanner (no permissions)" pt-scanner-build:"File scanner builds"; do
  "${G[@]}" iam service-accounts describe "${sa%%:*}$at" >/dev/null 2>&1 || "${G[@]}" iam service-accounts create "${sa%%:*}" --display-name "${sa#*:}"
done
"${G[@]}" artifacts repositories describe pt-scanner --location "$REGION" >/dev/null 2>&1 || \
  "${G[@]}" artifacts repositories create pt-scanner --location "$REGION" --repository-format docker --description "Virus scanner images"
POLICY=$(mktemp); BUILD=$(mktemp --suffix=.json); SOURCE=$(mktemp --suffix=.tgz); trap 'rm -f "$POLICY" "$BUILD" "$SOURCE"' EXIT
echo '[{"name":"keep-3","action":{"type":"Keep"},"mostRecentVersions":{"keepCount":3}},{"name":"old","action":{"type":"Delete"},"condition":{"olderThan":"3d"}}]' > "$POLICY"
"${G[@]}" artifacts repositories set-cleanup-policies pt-scanner --location "$REGION" --policy "$POLICY" --no-dry-run >/dev/null
"${G[@]}" storage buckets describe "gs://$BUCKET" >/dev/null 2>&1 || \
  "${G[@]}" storage buckets create "gs://$BUCKET" --location "$REGION" --uniform-bucket-level-access --public-access-prevention
B="serviceAccount:$BUILD_SA"
again "${G[@]}" storage buckets add-iam-policy-binding "gs://$BUCKET" --member "$B" --role roles/storage.objectViewer >/dev/null
again "${G[@]}" artifacts repositories add-iam-policy-binding pt-scanner --location "$REGION" --member "$B" --role roles/artifactregistry.writer >/dev/null
for role in roles/cloudbuild.builds.editor roles/logging.logWriter; do
  again "${G[@]}" projects add-iam-policy-binding "$PROJECT_ID" --member "$B" --role "$role" --condition None >/dev/null
done
for sa in "$BUILD_SA" "$RUN_SA"; do
  again "${G[@]}" iam service-accounts add-iam-policy-binding "$sa" --member "$B" --role roles/iam.serviceAccountUser >/dev/null
done

echo "== 2/6 Building the scanner with today's virus signatures (about 6 minutes)"
tar -C ../scanner -czf "$SOURCE" Dockerfile .dockerignore go.mod main.go main_test.go clamd.conf
"${G[@]}" storage cp "$SOURCE" "gs://$BUCKET/source.tgz"
# The same recipe runs now and at night. An image that misses the virus test file, or needs too much memory, is never put to use.
recipe() { # [update]: also put the new image to use
  python3 - "$IMAGE" "$BUCKET" "$BUILD_SA" "$PROJECT_ID" "$NAME" "$REGION" "${1:-}" <<'PY'
import json, sys
image, bucket, account, project, name, region, update = sys.argv[1:]
tag = image + ":$BUILD_ID"
docker = "gcr.io/cloud-builders/docker"
steps = [
    {"name": docker, "env": ["DOCKER_BUILDKIT=1"], "args": ["build", "--pull", "--no-cache", "-t", tag, "."]},
    {"name": docker, "args": ["run", "--rm", "--network", "none", "--memory", "2g", "--memory-swap", "2g", "--read-only", "--tmpfs", "/tmp", tag, "selftest"]},
    {"name": docker, "args": ["push", tag]},
]
if update:
    steps.append({"name": "gcr.io/google.com/cloudsdktool/google-cloud-cli:slim", "entrypoint": "gcloud",
                  "args": ["run", "services", "update", name, "--image", tag, "--region", region, "--project", project, "--quiet"]})
json.dump({"source": {"storageSource": {"bucket": bucket, "object": "source.tgz"}}, "steps": steps, "timeout": "1800s",
           "serviceAccount": f"projects/{project}/serviceAccounts/{account}", "options": {"logging": "CLOUD_LOGGING_ONLY"}}, sys.stdout)
PY
}
recipe | python3 -c 'import json,sys; b=json.load(sys.stdin); del b["source"]; json.dump(b,sys.stdout)' > "$BUILD"
build() { ID=$("${G[@]}" builds submit "gs://$BUCKET/source.tgz" --gcs-source-staging-dir "gs://$BUCKET/staging" --config "$BUILD" --region "$REGION" --async --format 'value(id)') && [ -n "$ID" ]; }
# The staging folder is ours: gcloud's default one is a bucket the build account can't (and shouldn't) read.
again build
while :; do
  STATUS=$("${G[@]}" builds describe "$ID" --region "$REGION" --format 'value(status)' || echo UNKNOWN)
  case "$STATUS" in
    SUCCESS) echo "Built, and the self-test passed."; break;;
    QUEUED|PENDING|WORKING|UNKNOWN) sleep 15;;
    *) echo "The build ended with $STATUS. Its log: https://console.cloud.google.com/cloud-build/builds;region=$REGION/$ID?project=$PROJECT_ID" >&2; exit 1;;
  esac
done

echo "== 3/6 Starting it (sleeps when unused, at most 2 at a time)"
# HTTP/2 to the container: over HTTP/1 Cloud Run refuses anything bigger than 32 MiB. One file at a time per instance, because its memory holds the file.
"${G[@]}" run deploy "$NAME" --image "$IMAGE:$ID" --region "$REGION" --service-account "$RUN_SA" --no-allow-unauthenticated \
  --use-http2 --port 8080 --cpu 1 --memory 2Gi --cpu-boost --concurrency 1 --min-instances 0 --max-instances 2 --timeout 120
"${G[@]}" run services add-iam-policy-binding "$NAME" --region "$REGION" --member "serviceAccount:$APP_SA" --role roles/run.invoker >/dev/null
"${G[@]}" run services add-iam-policy-binding "$NAME" --region "$REGION" --member "$B" --role roles/run.developer >/dev/null
URL=$("${G[@]}" run services describe "$NAME" --region "$REGION" --format 'value(status.url)')
case "$URL" in https://*) ;; *) echo "The service has no address yet. Run this again in a minute." >&2; exit 1;; esac

echo "== 4/6 New signatures every ${EVERY:-week} at 02:20"
recipe update > "$BUILD"
ACTION=create; HEADERS=--headers
if "${G[@]}" scheduler jobs describe "$JOB" --location "$REGION" >/dev/null 2>&1; then ACTION=update; HEADERS=--update-headers; fi
again "${G[@]}" scheduler jobs "$ACTION" http "$JOB" --location "$REGION" --schedule "$CRON" --time-zone Asia/Kolkata \
  --uri "https://cloudbuild.googleapis.com/v1/projects/$PROJECT_ID/locations/$REGION/builds" --http-method POST "$HEADERS" Content-Type=application/json \
  --message-body-from-file "$BUILD" --oauth-service-account-email "$BUILD_SA" >/dev/null

echo "== 5/6 Telling the app"
echo "Files__ScannerUrl=$URL" | on_server scanner

echo "== 6/6 Self-test, from the app's own server"
again on_server scanner-test </dev/null
printf '\nThe virus check is on. Owner admin panel > Health shows its state and the date of its signatures.\n'
