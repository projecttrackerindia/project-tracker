#!/usr/bin/env bash
# Gives the live app the newest Claude key from Secret Manager (ANTHROPIC_API_KEY), after asking Anthropic whether it works.
# The key is never printed. Restarts only the API, which takes a few seconds. Run it after saving a new version of the secret.
#   PROJECT_ID=your-project-id ./deploy/side-by-side/claude-key.sh
set -euo pipefail
G=(gcloud --project "${PROJECT_ID:?Set PROJECT_ID first}" --quiet); VM=(compute ssh pt-app --zone asia-south1-a)
KEY=$("${G[@]}" secrets versions access latest --secret ANTHROPIC_API_KEY | tr -d '[:space:]"'"'")
[[ "$KEY" == sk-ant-* ]] || { echo "The newest version of ANTHROPIC_API_KEY doesn't look like a Claude key. Nothing was changed." >&2; exit 1; }
# A real, tiny question: a key can be valid and still have no credit. curl reads the key from its own input, not the command line.
CODE=$(printf 'header = "x-api-key: %s"\n' "$KEY" | curl -s -K - -o /tmp/claude-answer -w '%{http_code}' https://api.anthropic.com/v1/messages -H 'anthropic-version: 2026-10-21' \
  -H 'content-type: application/json' -d '{"model":"claude-haiku-5-5","max_tokens":16,"messages":[{"role":"user","content":"Say ok"}]}')
if [ "$CODE" != 200 ]; then
  echo "Anthropic answered $CODE: $(grep -o '"message": *"[^"]*"' /tmp/claude-answer | head -1). Nothing was changed." >&2; rm -f /tmp/claude-answer; exit 1
fi
rm -f /tmp/claude-answer; echo "Anthropic accepts this key."
printf 'Ai__AnthropicApiKey=%s\n' "$KEY" | "${G[@]}" "${VM[@]}" --command 'sudo bash /opt/pt2/on-server.sh extras'
"${G[@]}" "${VM[@]}" --command 'sudo bash -c "cd /opt/pt2 && [ ! -e db-local ] || export COMPOSE_FILE=docker-compose.yml:docker-compose.db.yml; docker compose up -d --no-deps pt2-api"'
for _ in $(seq 30); do [ "$(curl -s -m 5 -o /dev/null -w '%{http_code}' https://app.projecttracker.in/health)" = 200 ] && { echo "CLAUDE-OK: the AI agents can answer now."; exit 0; }; sleep 3; done
echo "The app does not answer yet." >&2; exit 1
