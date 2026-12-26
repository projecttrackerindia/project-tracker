#!/usr/bin/env bash
# Puts the new Project Tracker live at app.projecttracker.in, on the server that runs projecttracker.in today.
# The current site, its database and its files are not changed. Safe to run again (that is also how you update).
#
#   Run in Google Cloud Shell, signed in as the owner of the project:
#     PROJECT_ID=your-project-id ./deploy/side-by-side/go-live.sh          go live, or update
#     PROJECT_ID=your-project-id ./deploy/side-by-side/go-live.sh off      take the new app off again (data is kept)
#     PROJECT_ID=your-project-id ./deploy/side-by-side/go-live.sh clean    free disk space: removes old release images
#                                                                          nobody uses, keeping the 3 newest of each
#     PROJECT_ID=your-project-id ./deploy/side-by-side/go-live.sh edge     once: a current Caddy (post-quantum HTTPS) with few rights. Both
#                                                                          addresses are off for some seconds; it goes back by itself if it fails
#   Options, set in front of the command:
#     ADMINS=a@x.in,b@x.in   who may open the owner admin panel (default support@projecttracker.in)
#     SITE=on | SITE=off     put the new public website on projecttracker.in, or give that address back to the earlier site
#                            (remembered; without it nothing changes there)
#     PAYMENTS=off           go live without online payment (default: the Razorpay key in Secret Manager)
#     AI=off                 go live without the assistant (default: the Claude key in Secret Manager)
#     SCAN=off               release even though the check of the images found a critical security hole that has a fix
#     GSTIN=...              your GST number. Only then is 18% GST added to prices.
set -euo pipefail
cd "$(dirname "$0")"
# shellcheck source=cloud.sh
. ./cloud.sh
SQL=pt-db
HOST="${HOST:-app.projecttracker.in}"; SITE_HOST=projecttracker.in
IMAGES="$REGION-docker.pkg.dev/$PROJECT_ID/pt"; BUCKET="$PROJECT_ID-pt2-files"
SA="pt-app@$PROJECT_ID.iam.gserviceaccount.com"
KMS_KEY="projects/$PROJECT_ID/locations/$REGION/keyRings/projecttracker/cryptoKeys/pt2-workspaces"
TAG=$(git rev-parse --short HEAD)
server() { on_vm "sudo HOST='$HOST' IMAGES='$IMAGES' TAG='$TAG' BUCKET='$BUCKET' KMS_KEY='$KMS_KEY' FORCE='${FORCE:-}' SITE='${SITE:-}' SITE_HOST='$SITE_HOST' bash /opt/pt2/on-server.sh $1"; }
if [ "${1:-}" = off ]; then server off; exit 0; fi
if [ "${1:-}" = clean ]; then update_scripts on-server.sh; server clean; exit 0; fi
if [ "${1:-}" = edge ]; then update_scripts on-server.sh; server edge; exit 0; fi

echo "== 1/6 Checking the current server"
"${G[@]}" compute instances describe "$VM" --zone "$ZONE" --format='value(status)'
IP=$("${G[@]}" compute addresses describe pt-ip --region "$REGION" --format='value(address)')
FREE=$(on_vm "df -Pm / | awk 'NR==2{print \$4}'" | tr -dc '0-9')
echo "Free disk space on the server: ${FREE:-unknown} MB"
[ "${FREE:-0}" -ge 4000 ] || { echo "Too little to add the new app safely (4000 MB needed). Nothing was changed. Free some first: $0 clean" >&2; exit 1; }

echo "== 2/6 Backing up the current database, then making the new app's own database, key and file store"
"${G[@]}" services enable cloudkms.googleapis.com storage.googleapis.com
LOCAL_DB=$(on_vm 'sudo test -e /opt/pt2/db-local && echo yes || echo no' | tr -d '\r' | tail -1)
if [ "$LOCAL_DB" = no ] && ! "${G[@]}" sql databases describe project_tracker --instance "$SQL" >/dev/null 2>&1; then
  "${G[@]}" sql backups create --instance "$SQL" --description "Before the new app"
  "${G[@]}" sql databases create project_tracker --instance "$SQL"
fi
"${G[@]}" kms keyrings describe projecttracker --location "$REGION" >/dev/null 2>&1 || "${G[@]}" kms keyrings create projecttracker --location "$REGION"
"${G[@]}" kms keys describe pt2-workspaces --keyring projecttracker --location "$REGION" >/dev/null 2>&1 || \
  "${G[@]}" kms keys create pt2-workspaces --keyring projecttracker --location "$REGION" --purpose encryption
# A new version every 90 days. Older versions stay, because older workspace keys are locked with them: never destroy one.
[ -n "$("${G[@]}" kms keys describe pt2-workspaces --keyring projecttracker --location "$REGION" --format='value(rotationPeriod)')" ] || \
  "${G[@]}" kms keys update pt2-workspaces --keyring projecttracker --location "$REGION" --rotation-period=90d --next-rotation-time="$(date -u -d '+90 days' +%Y-%m-%dT%H:%M:%SZ)" || \
  echo "Could not switch on the rotation of the encryption key. Nothing else is affected." >&2
"${G[@]}" kms keys add-iam-policy-binding pt2-workspaces --keyring projecttracker --location "$REGION" \
  --member "serviceAccount:$SA" --role roles/cloudkms.cryptoKeyEncrypterDecrypter >/dev/null
"${G[@]}" storage buckets describe "gs://$BUCKET" >/dev/null 2>&1 || \
  "${G[@]}" storage buckets create "gs://$BUCKET" --location "$REGION" --uniform-bucket-level-access --public-access-prevention
"${G[@]}" storage buckets add-iam-policy-binding "gs://$BUCKET" --member "serviceAccount:$SA" --role roles/storage.objectUser >/dev/null

echo "== 3/6 Building version $TAG (about 5 minutes the first time)"
build() { # <image> <target or -> <folder> [NAME=value for the build ...]. Built inside Google Cloud: Cloud Shell's own connection is often too slow or refuses uploads.
  local image="$IMAGES/$1:$TAG" config try
  if "${G[@]}" artifacts docker images describe "$image" >/dev/null 2>&1; then echo "$1 is already built."; return; fi
  config=$(mktemp --suffix=.json)
  python3 -c 'import json,sys; i,t,*a=sys.argv[1:]; json.dump({"steps":[{"name":"gcr.io/cloud-builders/docker","env":["DOCKER_BUILDKIT=1"],"args":["build","-t",i]+(["--target",t] if t!="-" else [])+[x for v in a for x in ("--build-arg",v)]+["."]}],"images":[i]},sys.stdout)' "$image" "$2" "${@:4}" > "$config"
  for try in 1 2 3; do
    "${G[@]}" builds submit "$3" --config "$config" --region "$REGION" && { rm -f "$config"; return; }
    echo "Building $1 failed (try $try)"; sleep 10
  done
  rm -f "$config"; return 1
}
build pt2-api api ../../backend
build pt2-migrate migrate ../../backend
build pt2-app - ../../app
build pt2-site - ../../website "NEXT_PUBLIC_APP_URL=https://$HOST" "NEXT_PUBLIC_SITE_URL=https://$SITE_HOST"
scan() { # looks for known security holes in the images, before anything changes on the server. Only a critical one that already has a fix stops the release.
  local config; config=$(mktemp --suffix=.json)
  # Images are fetched and saved by Google's own Docker step; the scanner reads files and is pinned to exact content.
  python3 - "$TAG" "$IMAGES" > "$config" <<'PY'
import json, sys
tag, images = sys.argv[1:]
names = ["pt2-api", "pt2-migrate", "pt2-app", "pt2-site"]
save = "set -e; " + "; ".join(f"docker pull -q {images}/{n}:{tag}; docker save -o /workspace/{n}.tar {images}/{n}:{tag}" for n in names)
look = """found=
for n in %s; do
  echo "== $n"; code=0
  trivy image --input /workspace/$n.tar --scanners vuln --severity CRITICAL --ignore-unfixed --exit-code 10 --no-progress || code=$?
  if [ $code = 10 ]; then found="$found $n"; elif [ $code != 0 ]; then echo "WARNING: $n could not be checked (code $code). That does not stop the release."; fi
done
[ -z "$found" ] || { echo "CRITICAL holes with a fix in:$found"; exit 1; }""" % " ".join(names)
json.dump({"steps": [
    {"name": "gcr.io/cloud-builders/docker", "entrypoint": "bash", "args": ["-c", save]},
    {"name": "mirror.gcr.io/aquasec/trivy:0.77.0@sha256:6c905f47039ccead7e05e9c452b9a880e02d5a410d7eb6b70fa71fd9f7f54a36", "entrypoint": "sh", "args": ["-c", look.replace("$", "$$")]},
], "timeout": "900s"}, sys.stdout)
PY
  if ! "${G[@]}" builds submit --no-source --config "$config" --region "$REGION"; then
    rm -f "$config"
    echo "The images did not pass the check for known security holes (the lines above say why). Nothing was changed on the server." >&2
    echo "Update the package or base image it names. To release anyway: SCAN=off in front of the same command." >&2; exit 1
  fi
  rm -f "$config"
}
if [ "${SCAN:-on}" = off ]; then echo "The check for known security holes was skipped (SCAN=off)."; else echo "Checking the images for known security holes"; scan; fi

echo "== 4/6 Settings (email is taken from the current site; keys are made on the server and never shown)"
upload
if [ "$(on_vm 'sudo test -s /opt/pt2/api.env && echo yes || echo no' | tr -d '\r' | tail -1)" = yes ]; then
  server settings </dev/null
else
  PASS=$(openssl rand -hex 24) # sent over ssh's standard input, so it is in no command line on the server
  "${G[@]}" sql users create pt2 --instance "$SQL" --password "$PASS" 2>/dev/null || "${G[@]}" sql users set-password pt2 --instance "$SQL" --password "$PASS"
  printf '%s\n' "$PASS" | server settings
fi
# Payment and Claude keys go from Secret Manager straight into ssh's standard input: never printed, never on a command line.
secret() { "${G[@]}" secrets versions access latest --secret "$1" 2>/dev/null || true; }
{
  echo "Platform__Admins=${ADMINS:-support@projecttracker.in}"
  [ -z "${GSTIN:-}" ] || echo "Billing__Gstin=$GSTIN"
  if [ "${PAYMENTS:-on}" = off ]; then printf 'Billing__RazorpayKeyId=\nBilling__RazorpayKeySecret=\n'
  else
    ID=$(secret razorpay-key-id); KEY=$(secret razorpay-key-secret); HOOK=$(secret razorpay-webhook-secret)
    if [ -n "$ID" ] && [ -n "$KEY" ]; then
      printf 'Billing__RazorpayKeyId=%s\nBilling__RazorpayKeySecret=%s\nBilling__RazorpayWebhookSecret=%s\n' "$ID" "$KEY" "$HOOK"
      case "$ID" in rzp_live_*) echo "Razorpay: LIVE key, customers are really charged." >&2;; *) echo "Razorpay: test key." >&2;; esac
    else echo "No Razorpay key in Secret Manager: plans are sold by email." >&2; fi
  fi
  if [ "${AI:-on}" = off ]; then echo "Ai__AnthropicApiKey="
  else
    CLAUDE=$(secret ANTHROPIC_API_KEY)
    if [ -n "$CLAUDE" ]; then printf 'Ai__AnthropicApiKey=%s\n' "$CLAUDE"; 
      # Finding a key isn't enough: it may have been deleted at Anthropic. (claude-key.sh tests and swaps it.)
      CODE=$(printf 'header = "x-api-key: %s"\n' "$CLAUDE" | curl -s -K - -m 15 -o /dev/null -w '%{http_code}' https://api.anthropic.com/v1/models -H 'anthropic-version: 2026-10-21' || true)
      if [ "$CODE" = 200 ]; then echo "Assistant: Claude accepts the key. Each workspace still has to turn it on." >&2; else echo "WARNING: Claude refuses the saved key (answer $CODE), so the AI agents can't answer. Save a new one and run claude-key.sh." >&2; fi
    else echo "No ANTHROPIC_API_KEY in Secret Manager: the assistant stays as it was, or hidden if it was never set up." >&2; fi
  fi
  # Notifications for the Android app, once phone-push.sh has set them up. These four are in every app that uses Firebase and are no secret.
  FIRE=https://firebase.googleapis.com/v1beta1/projects/$PROJECT_ID/androidApps; AUTH=$(printf 'header = "Authorization: Bearer %s"\n' "$(gcloud auth print-access-token)")
  APPID=$(printf '%s\n' "$AUTH" | curl -s -K - -H "X-Goog-User-Project: $PROJECT_ID" "$FIRE" | python3 -c "import json,sys; print(next((a['appId'] for a in json.load(sys.stdin).get('apps',[]) if a['packageName']=='in.projecttracker.app'),''))" 2>/dev/null || true)
  if [ -n "$APPID" ]; then
    printf '%s\n' "$AUTH" | curl -s -K - -H "X-Goog-User-Project: $PROJECT_ID" "$FIRE/$APPID/config" | python3 -c "
import base64,json,sys
c=json.loads(base64.b64decode(json.load(sys.stdin)['configFileContents'])); a=next(x for x in c['client'] if x['client_info']['mobilesdk_app_id']==sys.argv[1])
print('Push__Project='+c['project_info']['project_id'], 'Push__Sender='+c['project_info']['project_number'], 'Push__AppId='+sys.argv[1], 'Push__ApiKey='+a['api_key'][0]['current_key'], sep='\n')" "$APPID" && echo "Phone notifications: on." >&2
  else echo "Phone notifications: not set up yet (phone-push.sh)." >&2; fi
} | server extras

echo "== 5/6 Creating the tables and starting the new app"
server start

echo "== 6/6 Web address"
points() { [ "$(curl -s "https://dns.google/resolve?name=$HOST&type=A" | grep -o "\"data\":\"$IP\"" | head -1)" ]; }
if ! points; then
  ZONE_NAME=$("${G[@]}" dns managed-zones list --filter='dnsName=projecttracker.in.' --format='value(name)' 2>/dev/null | head -1 || true)
  if [ -n "$ZONE_NAME" ]; then "${G[@]}" dns record-sets create "$HOST." --zone "$ZONE_NAME" --type A --ttl 300 --rrdatas "$IP" || true
  else printf '\n  Add this record where you manage the domain projecttracker.in, then leave this window open:\n\n      Type: A    Name: %s    Value: %s\n\n' "${HOST%%.*}" "$IP"; fi
  echo "Waiting for the address to work (up to 30 minutes)..."
  for _ in $(seq 120); do points && break; sleep 15; done
  points || { echo "The address does not point here yet. Everything else is ready: run this script again once it does." >&2; exit 1; }
fi
server publish
for _ in $(seq 30); do
  if [ "$(curl -s -m 10 -o /dev/null -w '%{http_code}' "https://$HOST/health" || true)" = 200 ] && grep -q 'Project Tracker' <<<"$(curl -s -m 10 "https://$HOST/")"; then
    [ "$(curl -s -m 10 -o /dev/null -w '%{http_code}' https://projecttracker.in/)" = 200 ] && echo "The current site still answers."
    printf '\nLIVE: https://%s   Create your workspace there; the first person becomes its owner.\n' "$HOST"; exit 0
  fi; sleep 5
done
echo "The app runs, but https://$HOST does not answer yet. The certificate can take a few minutes; try it in the browser, or run this again." >&2; exit 1
