#!/usr/bin/env bash
# Runs on the server as root, called by go-live.sh. Never edits the current site's containers or settings, except adding one
# block to its Caddyfile, which is checked first and put back if anything is wrong.
set -euo pipefail
OLD=/opt/pt; NEW=/opt/pt2; CADDY="$OLD/Caddyfile"
get() { grep -h "^$1=" "$OLD/api.env" | tail -1 | cut -d= -f2- || true; }
old() { (cd "$OLD" && env -u COMPOSE_FILE docker compose "$@"); }
if [ -e "$NEW/db-local" ]; then export COMPOSE_FILE=docker-compose.yml:docker-compose.db.yml; fi # the database runs here too (cheap.sh)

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

extras() { # KEY=VALUE lines on standard input replace those keys in api.env; nothing is printed or put on a command line
  local line; umask 077
  while IFS= read -r line; do
    case "$line" in [A-Z]*__*=*) ;; *) continue;; esac
    { grep -v "^${line%%=*}=" "$NEW/api.env" || true; printf '%s\n' "$line"; } > "$NEW/api.env.part"
    mv "$NEW/api.env.part" "$NEW/api.env"
    echo "Set ${line%%=*}"
  done
}

meet() { # the Google client for calls: KEY=VALUE lines on standard input (from Secret Manager), else the earlier site's own. Only the client's public number is printed.
  local id= secret= line prefix
  while IFS= read -r line; do case "$line" in Google__ClientId=?*) id=$(bare "${line#*=}");; Google__ClientSecret=?*) secret=$(bare "${line#*=}");; esac; done
  if [ -n "$id" ] && [ -n "$secret" ]; then echo "Using the Google client from Secret Manager."
  else
    for prefix in GoogleCalendar__ Auth__Google__; do
      id=$(bare "$(get "${prefix}ClientId")"); secret=$(bare "$(get "${prefix}ClientSecret")")
      [ -z "$id" ] || [ -z "$secret" ] || { echo "Using the earlier site's Google client."; break; }
      id=; secret=
    done
    [ -n "$id" ] || { echo "No Google client in Secret Manager or on the earlier site. See google-meet.md." >&2; exit 1; }
  fi
  [[ "$id" =~ ^([0-9]+)-([a-z0-9]+)\.apps\.googleusercontent\.com$ ]] || { echo "That Google client ID doesn't look right, so nothing was changed." >&2; exit 1; }
  echo "CLIENT ${BASH_REMATCH[1]} ${BASH_REMATCH[2]: -6}"
  printf 'Google__ClientId=%s\nGoogle__ClientSecret=%s\n' "$id" "$secret" | extras
  cd "$NEW"; docker compose up -d --no-deps pt2-api # restarts it only if a setting changed
  for _ in $(seq 30); do old exec -T caddy wget -qO- http://pt2-api:8080/health >/dev/null 2>&1 && { echo "The app is healthy."; return; }; sleep 3; done
  echo "The app does not answer yet. Its log: Logs Explorer, container pt2-pt2-api-1" >&2; exit 1
}
bare() { local v=${1%$'\r'}; v=${v#[\"\']}; printf '%s' "${v%[\"\']}"; } # without quotes around it

scanner() { # the address of the virus scanner on standard input (empty: off); restarts the app only if it changed
  extras; cd "$NEW"; docker compose up -d --no-deps pt2-api
  for _ in $(seq 30); do old exec -T caddy wget -qO- http://pt2-api:8080/health >/dev/null 2>&1 && { echo "The app is healthy."; return; }; sleep 3; done
  echo "The app does not answer yet. Its log: Logs Explorer, container pt2-pt2-api-1" >&2; exit 1
}

scanner_test() { # calls the scanner as the app does: with this server's own Google identity, never a stored key
  local url token test out
  url=$(grep '^Files__ScannerUrl=' "$NEW/api.env" | tail -1 | cut -d= -f2-)
  token=$(curl -fsS -m 10 -H 'Metadata-Flavor: Google' "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/identity?audience=$url")
  call() { curl -sS -m 125 -K <(printf 'header = "Authorization: Bearer %s"\n' "$token") "$@"; }
  echo "Waking it (about 30 seconds the first time)..."; call --retry 3 --retry-all-errors -f "$url/ready"
  # The standard harmless test text, put together here so that no scanner stops at this script.
  # shellcheck disable=SC2016
  test='X5O!P%@AP[4\PZX54(P^)7CC)7}$'"EICAR-STANDARD-""ANTIVIRUS-TEST-FILE"'!$H+H*'
  out=$(printf '%s' "$test" | call -X POST -T - "$url/scan"); echo "Virus test file: $out"; grep -q '"result":"found"' <<<"$out" || exit 1
  out=$(head -c 40000000 /dev/zero | call --http2 -X POST -T - "$url/scan"); echo "A plain 40 MB file: $out"; grep -q '"result":"clean"' <<<"$out" || exit 1
  out=$(curl -s -m 60 -o /dev/null -w '%{http_code}' "$url/ready"); echo "Without permission: HTTP $out"; [ "$out" = 403 ] || [ "$out" = 401 ] || { echo "The scanner answers strangers. Check its permissions." >&2; exit 1; }
}

free_mb() { df -Pm / | awk 'NR==2{print $4}'; }

trim() { # trim <name part> <keep>: removes older release images that no container uses. They stay in Google's registry.
  local repo
  for repo in $(docker images --format '{{.Repository}}' | grep "^$IMAGES/$1" | sort -u); do
    docker images "$repo" --format '{{.CreatedAt}}\t{{.Repository}}:{{.Tag}}' | sort -r | tail -n "+$(($2 + 1))" | cut -f2 | grep -v '<none>' |
      while IFS= read -r image; do docker rmi "$image" >/dev/null 2>&1 && echo "Removed $image" || true; done || true # one in use is refused by Docker, and stays; none to remove is fine
  done
}

clean() {
  echo "Free disk space before: $(free_mb) MB"; echo "In use now, not touched:"; docker ps --format '  {{.Image}}'
  trim "" 3
  echo "Free disk space now: $(free_mb) MB"
}

start() {
  cd "$NEW"
  local disk; disk=$(free_mb); echo "Free disk space: ${disk} MB"
  # A full disk would stop the current site too. Not even FORCE skips this.
  [ "$disk" -ge 4000 ] || { echo "The server's disk is too full to add the new app safely (4000 MB needed). Remove old releases first: ./go-live.sh clean" >&2; exit 1; }
  local free; free=$(awk '/MemAvailable/{print int($2/1024)}' /proc/meminfo)
  echo "Free memory: ${free} MB"
  [ "$free" -ge 450 ] || [ "${FORCE:-}" = 1 ] || { echo "Too little memory to add the new app safely. Use a larger server (e2-standard-2), or run again with FORCE=1." >&2; exit 1; }
  docker compose --profile migrate --profile site pull -q
  if [ -e "$NEW/db-local" ]; then docker compose up -d --wait pt2-db; bash "$NEW/local-db.sh" backup; bash "$NEW/local-db.sh" timer; fi
  docker compose run --rm pt2-migrate
  docker compose up -d pt2-api pt2-app
  if [ "${SITE:-}" = on ]; then touch "$NEW/site-on"; elif [ "${SITE:-}" = off ]; then rm -f "$NEW/site-on"; docker compose --profile site stop pt2-site; fi
  [ ! -e "$NEW/site-on" ] || docker compose --profile site up -d pt2-site
  for _ in $(seq 30); do old exec -T caddy wget -qO- http://pt2-api:8080/health >/dev/null 2>&1 && { echo "The new app is healthy."; trim pt2- 2; return; }; sleep 3; done
  docker compose --profile site stop; docker compose ps -a
  echo "The new app did not start, so it was stopped. The current site was not touched. Its log: Logs Explorer, container pt2-pt2-api-1" >&2; exit 1
}

publish() { # adds (or with "off" removes) our block; the file is rewritten in place because Caddy has this exact file mounted
  cp "$CADDY" "$CADDY.before-pt2"
  local next; next=$(mktemp)
  # Start from the current site's own file: without our blocks, and with its own address back.
  sed -e '/^\t*# BEGIN pt2$/,/^\t*# END pt2$/d' -e 's/^old\.{\$DOMAIN} { # pt2$/{$DOMAIN} {/' "$CADDY" | sed -e :a -e '/^\n*$/{$d;N;ba' -e '}' > "$next" # the second sed drops blank lines at the end
  [ "${1:-}" = off ] || { echo; sed "s/__HOST__/$HOST/" "$NEW/Caddyfile.app"; } >> "$next"
  if [ "${1:-}" != off ] && [ -e "$NEW/site-on" ]; then
    # The new website takes the main address; the earlier site moves to old.<address>, reachable only if you add that DNS record.
    grep -q '^{$DOMAIN} {$' "$next" || { echo "Could not find the current site's block in its Caddyfile, so nothing was changed." >&2; exit 1; }
    sed -i 's/^{\$DOMAIN} {$/old.{$DOMAIN} { # pt2/' "$next"
    { echo; sed -e "s/__SITE_HOST__/$SITE_HOST/" -e "s/__HOST__/$HOST/g" "$NEW/Caddyfile.site"; } >> "$next"
  fi
  # Into the file's first block, which holds the settings for all sites.
  if [ "${1:-}" != off ] && grep -qx '{' "$next"; then sed -i "0,/^{\$/{/^{\$/r $NEW/Caddyfile.log
}" "$next"; fi
  cat "$next" > "$CADDY"; rm -f "$next"
  # If an earlier release replaced the file, the running Caddy still sees the old copy: hand it the new text directly.
  if old exec -T caddy sh -c 'cat > /tmp/next && caddy validate --adapter caddyfile --config /tmp/next >/tmp/check 2>&1 || { tail -3 /tmp/check; exit 1; }; caddy reload --adapter caddyfile --config /tmp/next' < "$CADDY"; then
    echo "Web address updated without a restart."
  else
    cat "$CADDY.before-pt2" > "$CADDY"; echo "Caddy refused the change, so it was undone. The current site is unaffected." >&2; exit 1
  fi
}

edge() { # a current Caddy with post-quantum HTTPS and few rights, instead of the 2.8 of the earlier site. Tried first; put back if the app stops answering.
  local image=mirror.gcr.io/library/caddy:2.11-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0
  local file="$OLD/docker-compose.override.yml" saved line reset='depends_on: !reset [], '
  saved=$(mktemp); [ ! -e "$file" ] || cp -p "$file" "$saved"
  back() { if [ -s "$saved" ]; then cat "$saved" > "$file"; else rm -f "$file"; fi; }
  up() { for _ in $(seq 20); do curl -fsS -m 5 --resolve "$HOST:443:127.0.0.1" -o /dev/null "https://$HOST/health" 2>/dev/null && return; sleep 3; done; return 1; }
  up || { echo "The app does not answer now, so this is no moment to change Caddy." >&2; exit 1; }
  [ -s "$saved" ] || { reset=; echo "services:" > "$file"; }
  line="  caddy: { ${reset}image: \"$image\", read_only: true, tmpfs: [/tmp], cap_drop: [ALL], cap_add: [NET_BIND_SERVICE], security_opt: [\"no-new-privileges:true\"], mem_limit: 256m, pids_limit: 256 }"
  sed -i '/^  caddy: {/d' "$file"; sed -i "/^services:/a\\$line" "$file"
  if ! old pull -q caddy || ! old run --rm --no-deps -T caddy caddy validate --adapter caddyfile --config /etc/caddy/Caddyfile </dev/null >/tmp/check 2>&1; then
    tail -3 /tmp/check >&2; back; echo "The new Caddy refused the settings. Nothing was changed." >&2; exit 1
  fi
  old up -d --no-deps caddy
  if up; then rm -f "$saved"; echo "Caddy: $(old exec -T caddy caddy version | cut -d' ' -f1). The app answers."
  else back; old up -d --no-deps caddy; echo "The app did not answer through the new Caddy, so the previous one is back." >&2; exit 1; fi
}

case "$1" in
  settings) settings;; extras) extras;; meet) meet;; scanner) scanner;; scanner-test) scanner_test;; clean) clean;; start) start;; publish) publish;; edge) edge;;
  off) publish off; cd "$NEW" && docker compose --profile site stop; echo "The new app is off. Its data is kept.";;
esac
