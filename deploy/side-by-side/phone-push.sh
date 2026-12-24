#!/usr/bin/env bash
# Sets up notifications for the Android app, once. Safe to run again. Run it in Cloud Shell as the owner of the project:
#   PROJECT_ID=... ./deploy/side-by-side/phone-push.sh
# It adds the app to Firebase and gives the server the right to send notifications, and only that. Then run go-live.sh, which picks it up.
set -euo pipefail
: "${PROJECT_ID:?Set PROJECT_ID}"
APP=in.projecttracker.app
G=(gcloud --project "$PROJECT_ID" --quiet)
api() { curl -sS -X "$1" "https://firebase.googleapis.com/v1beta1/projects/$PROJECT_ID$2" -H "Authorization: Bearer $(gcloud auth print-access-token)" -H "X-Goog-User-Project: $PROJECT_ID" -H 'Content-Type: application/json' ${3:+-d "$3"}; }
read_json() { python3 -c "import json,sys; d=json.load(sys.stdin); print($1)"; }

"${G[@]}" services enable firebase.googleapis.com fcm.googleapis.com fcmregistrations.googleapis.com firebaseinstallations.googleapis.com
if [ "$(api GET "" | read_json "d.get('state','')")" != ACTIVE ]; then
  echo "Adding Firebase to the project"
  WHY=$(api POST ":addFirebase" '{}' | read_json "d.get('error',{}).get('message','')")
  [ -z "$WHY" ] || { echo "Google said: $WHY"; echo "The owner has to accept the Firebase terms once: https://console.firebase.google.com (Add project, choose this project). Then run this again."; exit 1; }
  for _ in $(seq 1 30); do sleep 4; [ "$(api GET "" | read_json "d.get('state','')")" = ACTIVE ] && break; done
fi
has() { api GET "/androidApps?pageSize=100" | read_json "next((a['appId'] for a in d.get('apps',[]) if a['packageName']=='$APP' and a.get('state','ACTIVE')=='ACTIVE'),'')"; }
if [ -z "$(has)" ]; then
  api POST "/androidApps" "{\"packageName\":\"$APP\",\"displayName\":\"Project Tracker\"}" >/dev/null
  for _ in $(seq 1 20); do sleep 3; [ -n "$(has)" ] && break; done
fi
[ -n "$(has)" ] || { echo "The app could not be added to Firebase."; exit 1; }
echo "Firebase knows the Android app."

# Only this one right. Google's ready-made roles for it could also change or read other things.
"${G[@]}" iam roles describe phonePush >/dev/null 2>&1 || "${G[@]}" iam roles create phonePush --title "Send phone notifications" --permissions cloudmessaging.messages.create >/dev/null
SA=$("${G[@]}" compute instances describe "${VM:-pt-app}" --zone "${ZONE:-asia-south1-a}" --format 'value(serviceAccounts[0].email)')
"${G[@]}" projects add-iam-policy-binding "$PROJECT_ID" --member "serviceAccount:$SA" --role "projects/$PROJECT_ID/roles/phonePush" --condition None >/dev/null
echo "The server may send notifications. PHONE-OK. Now run go-live.sh."
