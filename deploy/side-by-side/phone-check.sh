#!/usr/bin/env bash
# Asks Google, as the server, whether it may send phone notifications. Nothing is sent to anybody: the phone in it doesn't exist and
# Google is told only to check. Run in Cloud Shell: PROJECT_ID=... ./deploy/side-by-side/phone-check.sh
set -euo pipefail
: "${PROJECT_ID:?Set PROJECT_ID}"
cd "$(dirname "$0")"
# shellcheck source=/dev/null
source ./cloud.sh
CODE=$(on_vm "T=\$(curl -s -H 'Metadata-Flavor: Google' 'http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token' | sed 's/.*access_token\":\"\([^\"]*\).*/\1/'); printf 'header = \"Authorization: Bearer %s\"\n' \"\$T\" | curl -s -K - -o /dev/null -w 'code:%{http_code}' -H 'Content-Type: application/json' -d '{\"validate_only\":true,\"message\":{\"token\":\"not-a-phone\",\"data\":{\"e\":\"x\"}}}' https://fcm.googleapis.com/v1/projects/$PROJECT_ID/messages:send" | grep -o 'code:[0-9]*' || true)
case "$CODE" in
  code:400) echo "PUSH-RIGHT-OK: Google lets the server send, and noticed that this phone doesn't exist.";;
  code:403) echo "Google doesn't let the server send yet (403). A new right can take a few minutes.";;
  *) echo "Unexpected answer: ${CODE:-none}";;
esac
