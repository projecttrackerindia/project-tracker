#!/usr/bin/env bash
# Runs on the server as root, called by go-live.sh. Never edits the current site's containers or settings, except adding one
# block to its Caddyfile, which is checked first and put back if anything is wrong.
set -euo pipefail
OLD=/opt/pt; NEW=/opt/pt2; CADDY="$OLD/Caddyfile"
get() { grep -h "^$1=" "$OLD/api.env" | tail -1 | cut -d= -f2- || true; }
old() { (cd "$OLD" && docker compose "$@"); }

settings() { # makes api.env once; later runs keep every key
  mkdir -p "$NEW"; chmod 700 "$NEW"
  local net; net=$(docker inspect "$(old ps -q caddy)" --format '{{range $k,$v := .NetworkSettings.Networks}}{{$k}}{{"\n"}}{{end}}' | head -1)
  printf 'IMAGES=%s\nTAG=%s\nSITE_NETWORK=%s\n' "$IMAGES" "$TAG" "$net" > "$NEW/.env"
  if [ -s "$NEW/api.env" ]; then echo "Keeping the existing keys and settings."; return; fi
  local db_password; IFS= read -r db_password; [ -n "$db_password" ] || { echo "No database password was given." >&2; exit 1; }
  local host port user pass from
  case "$(get Email__Provider)" in
    [Ss]mtp) host=$(get Email__Smtp__Host); port=$(get Email__Smtp__Port); user=$(get Email__Smtp__Username); pass=$(get Email__Smtp__Password); from=$(get Email__Smtp__From);;
    [Rr]esend) host=smtp.resend.com; port=587; user=resend; pass=$(get Email__Resend__ApiKey); from=$(get Email__Resend__From);;
    *) echo "The current site has no email sending set up, and sign-in codes need it. Run deploy/gcp/mail.sh from main first." >&2; exit 1;;
  esac
  [ -n "$pass" ] && [ -n "$from" ] || { echo "Could not read the current site's email settings." >&2; exit 1; }
  umask 077
  cat > "$NEW/api.env.part" <<ENV
ASPNETCORE_ENVIRONMENT=Production
App__PublicUrl=https://$HOST
App__AllowedOrigins=https://$HOST
Auth__SecureCookies=true
Auth__JwtKey=$(openssl rand -base64 64 | tr -d '\n')
Auth__CodePepper=$(openssl rand -base64 32)
ConnectionStrings__Default=Host=cloudsql;Port=5432;Database=project_tracker;Username=pt2;Password=$db_password;SSL Mode=Disable;Maximum Pool Size=6
Database__AutoMigrate=false
Encryption__Provider=GcpKms
Encryption__GcpKmsKeyName=$KMS_KEY
Files__Provider=Gcs
Files__GcsBucket=$BUCKET
Network__ForwardLimit=1
Email__Provider=Smtp
Smtp__Host=$host
Smtp__Port=${port:-587}
Smtp__User=$user
Smtp__Password='$pass'
Smtp__From=$from
ENV
  mv "$NEW/api.env.part" "$NEW/api.env"
}

start() {
  cd "$NEW"
  local free; free=$(awk '/MemAvailable/{print int($2/1024)}' /proc/meminfo)
  echo "Free memory: ${free} MB"
  [ "$free" -ge 450 ] || [ "${FORCE:-}" = 1 ] || { echo "Too little memory to add the new app safely. Use a larger server (e2-standard-2), or run again with FORCE=1." >&2; exit 1; }
  docker compose --profile migrate pull -q
  docker compose run --rm pt2-migrate
  docker compose up -d pt2-api pt2-app
  for _ in $(seq 30); do old exec -T caddy wget -qO- http://pt2-api:8080/health >/dev/null 2>&1 && { echo "The new app is healthy."; return; }; sleep 3; done
  docker compose stop; docker compose ps -a
  echo "The new app did not start, so it was stopped. The current site was not touched. Its log: Logs Explorer, container pt2-pt2-api-1" >&2; exit 1
}

publish() { # adds (or with "off" removes) our block; the file is rewritten in place because Caddy has this exact file mounted
  cp "$CADDY" "$CADDY.before-pt2"
  local next; next=$(mktemp); sed '/^# BEGIN pt2$/,/^# END pt2$/d' "$CADDY" > "$next"
  [ "${1:-}" = off ] || { echo; sed "s/__HOST__/$HOST/" "$NEW/Caddyfile.app"; } >> "$next"
  cat "$next" > "$CADDY"; rm -f "$next"
  # If an earlier release replaced the file, the running Caddy still sees the old copy: hand it the new text directly.
  if old exec -T caddy sh -c 'cat > /tmp/next && caddy validate --adapter caddyfile --config /tmp/next >/tmp/check 2>&1 || { tail -3 /tmp/check; exit 1; }; caddy reload --adapter caddyfile --config /tmp/next' < "$CADDY"; then
    echo "Web address updated without a restart."
  else
    cat "$CADDY.before-pt2" > "$CADDY"; echo "Caddy refused the change, so it was undone. The current site is unaffected." >&2; exit 1
  fi
}

case "$1" in
  settings) settings;; start) start;; publish) publish;;
  off) publish off; cd "$NEW" && docker compose stop; echo "The new app is off. Its data is kept.";;
esac
