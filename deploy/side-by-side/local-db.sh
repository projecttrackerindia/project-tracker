#!/usr/bin/env bash
# Runs on the server as root, called by cheap.sh. Commands: export-old | move | back | backup | restore-test | roles | timer | stop-old
set -euo pipefail
OLD=/opt/pt; NEW=/opt/pt2
PG=$(sed -n 's/^ *image: \([^ ]*postgres[^ ]*\).*/\1/p' "$NEW/docker-compose.db.yml") # the same as the database itself
cd "$NEW"
# shellcheck disable=SC1091
. "$NEW/.env"
BACKUPS="${BACKUPS:-$(cat "$NEW/backup-bucket" 2>/dev/null || true)}"
dc() { if [ -e "$NEW/db-local" ] || [ "${WITH_DB:-}" = 1 ]; then docker compose -f docker-compose.yml -f docker-compose.db.yml "$@"; else docker compose -f docker-compose.yml "$@"; fi; }
part() { tr ';' '\n' <<<"$1" | sed 's/^ *//' | grep -i "^\($2\)=" | head -1 | cut -d= -f2-; }
setting() { grep -h '^ConnectionStrings__Default=' "$1" | tail -1 | cut -d= -f2-; }
# The database has a network of its own; Cloud SQL is reached over the earlier site's.
network() { case " $* " in *" pt2-db "*) docker inspect pt2-pt2-db-1 --format '{{range $k,$v := .NetworkSettings.Networks}}{{$k}}{{"\n"}}{{end}}' | head -1;; *) echo "$SITE_NETWORK";; esac; }
tool() { docker run --rm -i --network "$(network "$@")" -e PGPASSWORD -v "$NEW/dumps:/dumps" "$PG" "$@"; }
upload() { gcloud storage cp --quiet "$1" "gs://$BACKUPS/$2" >/dev/null 2>&1; }
healthy() { for _ in $(seq 40); do docker compose -f "$OLD/docker-compose.yml" --project-directory "$OLD" exec -T caddy wget -qO- http://pt2-api:8080/health >/dev/null 2>&1 && return; sleep 3; done; return 1; }
# Every table with its exact number of rows and a checksum of its content, to compare two databases.
FINGERPRINT="select format('select %L, count(*), coalesce(md5(string_agg(md5(t::text), '''' order by md5(t::text))), '''') from %I.%I t;', table_name, table_schema, table_name) from information_schema.tables where table_schema = 'public' and table_type = 'BASE TABLE' order by table_name"
fingerprint() { tool psql -h "$1" -U "$2" -d "$3" -At -v ON_ERROR_STOP=1 -c "$FINGERPRINT" | tool psql -h "$1" -U "$2" -d "$3" -At -v ON_ERROR_STOP=1; }
# Also to Cloud Logging, where an alert can watch for it (log name pt2-backup). Never holds data.
note() { gcloud logging write pt2-backup "$2" --severity="$1" --quiet >/dev/null 2>&1 || true; }
mkdir -p "$NEW/dumps"; chmod 700 "$NEW/dumps"; umask 077

export_old() { # the earlier site's whole database, into one file in the backup bucket
  local c; c=$(setting "$OLD/api.env"); local user; user=$(part "$c" "Username\|User Id\|User"); PGPASSWORD=$(part "$c" Password); export PGPASSWORD
  tool pg_dump -h cloudsql -U "$user" -d projectmanagement -Fc --no-owner --no-privileges -f /dumps/earlier-site.dump
  local tables; tables=$(tool pg_restore --list /dumps/earlier-site.dump | grep -c 'TABLE DATA'); [ "$tables" -gt 20 ] || { echo "The export of the earlier site looks incomplete ($tables tables)." >&2; exit 1; }
  # A copy that was never restored is only a hope: load it into a throwaway database and count the people in it.
  local there here; there=$(tool psql -h cloudsql -U "$user" -d projectmanagement -Atc 'select count(*) from "Users"')
  docker run --rm -i -v "$NEW/dumps:/dumps" -e POSTGRES_PASSWORD=x --tmpfs /var/lib/postgresql:size=700m "$PG" sh -c 'docker-entrypoint.sh postgres -c fsync=off >/dev/null 2>&1 & until psql -h 127.0.0.1 -U postgres -c "select 1" >/dev/null 2>&1; do sleep 1; done; pg_restore -h 127.0.0.1 -U postgres -d postgres --no-owner --no-privileges /dumps/earlier-site.dump 2>/tmp/err || true; psql -h 127.0.0.1 -U postgres -Atc "select count(*) from \"Users\""' </dev/null > /tmp/restored
  here=$(tail -1 /tmp/restored); rm -f /tmp/restored
  [ -n "$there" ] && [ "$there" = "$here" ] || { echo "The export of the earlier site did not restore correctly ($there people there, '$here' restored)." >&2; exit 1; }
  upload "$NEW/dumps/earlier-site.dump" "earlier-site/earlier-site.dump" || { echo "Could not store the export." >&2; exit 1; }
  echo "Earlier site exported and test-restored: $tables tables, $there accounts."
}

move() { # Cloud SQL -> this server. The app is off only between the copy and the switch.
  if [ -e "$NEW/db-local" ]; then echo "The database is already on this server."; return; fi
  local c user pass; c=$(setting "$NEW/api.env"); user=$(part "$c" Username); pass=$(part "$c" Password)
  printf '%s' "$pass" > "$NEW/db-password"; chmod 644 "$NEW/db-password" # the folder itself is closed to everyone but root
  export WITH_DB=1 PGPASSWORD="$pass"
  dc pull -q pt2-db; dc up -d pt2-db
  for _ in $(seq 40); do tool pg_isready -h pt2-db -U pt2 -d project_tracker >/dev/null 2>&1 && break; sleep 2; done
  dc stop pt2-api
  undo() { echo "The move failed, so the app goes back to its previous database. Nothing was lost." >&2; [ ! -e "$NEW/old/api.env.cloud" ] || cp -p "$NEW/old/api.env.cloud" "$NEW/api.env"; rm -f "$NEW/db-local"; dc up -d pt2-api; dc stop pt2-db; exit 1; }
  mkdir -p "$NEW/old"; chmod 700 "$NEW/old"; cp -p "$NEW/api.env" "$NEW/old/api.env.cloud" # go-live.sh deletes it once the new one works
  tool pg_dump -h cloudsql -U "$user" -d project_tracker -Fc --no-owner --no-privileges -f /dumps/move.dump || undo
  tool pg_restore -h pt2-db -U pt2 -d project_tracker --clean --if-exists --no-owner --no-privileges --exit-on-error --single-transaction /dumps/move.dump || undo
  fingerprint cloudsql "$user" project_tracker > "$NEW/dumps/a" || undo
  fingerprint pt2-db pt2 project_tracker > "$NEW/dumps/b" || undo
  if [ ! -s "$NEW/dumps/a" ] || ! cmp -s "$NEW/dumps/a" "$NEW/dumps/b"; then echo "The two copies differ." >&2; undo; fi
  sed -i '/^ConnectionStrings__Default=/s/Host=cloudsql;/Host=pt2-db;/' "$NEW/api.env"
  grep -q 'Host=pt2-db;' "$NEW/api.env" || undo
  touch "$NEW/db-local"; dc up -d pt2-api; healthy || undo
  echo "Moved: $(wc -l < "$NEW/dumps/a") tables, every row checked. The app runs on the new database."
  rm -f "$NEW/dumps/a" "$NEW/dumps/b" "$NEW/dumps/move.dump"
}

backup() {
  local f; f="project-tracker-$(date -u +%Y-%m-%dT%H%M%S).dump"; PGPASSWORD=$(cat "$NEW/db-password"); export PGPASSWORD
  if tool pg_dump -h pt2-db -U pt2 -d project_tracker -Fc --no-owner --no-privileges -f "/dumps/$f" && tool pg_restore --list "/dumps/$f" >/dev/null && upload "$NEW/dumps/$f" "app/$f"; then
    rm -f "$NEW/dumps/$f"; date -u +%FT%TZ > "$NEW/last-backup"; echo "Backup stored: $f"; note INFO "Backup stored"
  else rm -f "$NEW/dumps/$f"; logger -p user.err -t pt2-backup "Database backup FAILED" || true; note ERROR "Database backup FAILED"; echo "Database backup FAILED" >&2; exit 1; fi
}

restore_test() { # loads the newest backup of the bucket into a throwaway database without a network, and looks whether the data is there
  local c=pt2-restore-test d="$NEW/dumps/restore-test.dump" newest tables people
  bad() { note ERROR "Restore test FAILED: $1"; echo "Restore test FAILED: $1" >&2; exit 1; }
  trap 'docker rm -fv pt2-restore-test >/dev/null 2>&1 || true; rm -f "$NEW/dumps/restore-test.dump"' EXIT
  newest=$(gcloud storage ls "gs://$BACKUPS/app/" | sort | tail -1); [ -n "$newest" ] || bad "no backup found"
  gcloud storage cp --quiet "$newest" "$d" >/dev/null 2>&1 || bad "could not fetch the backup"
  [ "$(df -Pm / | awk 'NR==2{print $4}')" -gt "$(($(du -m "$d" | cut -f1) * 10 + 2000))" ] || bad "not enough free disk space"
  docker rm -fv "$c" >/dev/null 2>&1 || true
  docker run -d --name "$c" --network none --memory 384m --cpus 0.5 --log-driver none -e POSTGRES_PASSWORD=unused -v "$d:/backup:ro" "$PG" postgres -c fsync=off -c shared_buffers=32MB >/dev/null || bad "the test database did not start"
  # -h 127.0.0.1: while it sets itself up, the image runs a first server that answers only on its socket.
  for _ in $(seq 60); do docker exec "$c" pg_isready -q -h 127.0.0.1 -U postgres && break; sleep 2; done
  docker exec "$c" pg_restore -U postgres -d postgres --no-owner --no-privileges --exit-on-error /backup || bad "the backup did not load"
  tables=$(docker exec "$c" psql -U postgres -Atc "select count(*) from information_schema.tables where table_schema='public'")
  people=$(docker exec "$c" psql -U postgres -Atc 'select count(*) from "Members"')
  if [ "${tables:-0}" -lt 20 ] || [ "${people:-0}" -lt 1 ]; then bad "$tables tables, $people people"; fi
  date -u +%FT%TZ > "$NEW/last-restore-test"; note INFO "Restore test passed"; echo "Restore test passed: ${newest##*/}, $tables tables."
}

roles() { # pt2_app: the login of the API. Reads and writes rows; can't change tables, make logins, run programs or open other databases. Safe to run again.
  [ -s "$NEW/db-app-password" ] || openssl rand -hex 24 > "$NEW/db-app-password"
  local pw left; pw=$(cat "$NEW/db-app-password"); [[ "$pw" =~ ^[0-9a-f]{48}$ ]] || { echo "db-app-password is damaged. Delete it and run this again." >&2; exit 1; }
  docker exec -i pt2-pt2-db-1 psql -U pt2 -d project_tracker -q -v ON_ERROR_STOP=1 --single-transaction <<SQL
set local log_min_error_statement = panic; -- the password must not reach the log, even if this fails
do \$\$ begin if not exists (select from pg_roles where rolname = 'pt2_app') then create role pt2_app; end if; end \$\$;
alter role pt2_app with login nosuperuser nobypassrls nocreatedb nocreaterole noreplication noinherit connection limit 20 password '$pw';
do \$\$ declare d text; begin for d in select datname from pg_database where datname <> 'template0' loop execute format('revoke all on database %I from public', d); end loop; end \$\$;
grant connect on database project_tracker to pt2_app;
revoke all on schema public from public;
grant usage on schema public to pt2_app;
grant select, insert, update, delete on all tables in schema public to pt2_app;
grant usage, select on all sequences in schema public to pt2_app;
revoke insert, update, delete on "__EFMigrationsHistory" from pt2_app;
-- tables made by later releases
alter default privileges for role pt2 in schema public grant select, insert, update, delete on tables to pt2_app;
alter default privileges for role pt2 in schema public grant usage, select on sequences to pt2_app;
SQL
  # Look for what is missing with the login itself, before the app depends on it.
  left=$(PGPASSWORD=$pw tool psql -h pt2-db -U pt2_app -d project_tracker -At -v ON_ERROR_STOP=1 <<'SQL'
select (select count(*) from pg_class c where relnamespace = 'public'::regnamespace and relkind in ('r','p') and relname <> '__EFMigrationsHistory'
         and not (has_table_privilege(c.oid,'select') and has_table_privilege(c.oid,'insert') and has_table_privilege(c.oid,'update') and has_table_privilege(c.oid,'delete')))
     + (select count(*) from pg_class c where relnamespace = 'public'::regnamespace and case when relkind = 'S' then not has_sequence_privilege(c.oid,'usage') else false end)
     + (select count(*) from pg_roles where rolname = current_user and (rolsuper or rolcreaterole or rolcreatedb or rolbypassrls or rolreplication))
     + has_schema_privilege('public','create')::int;
SQL
) || left=unknown
  [ "$left" = 0 ] || { echo "The app's own database login is not right ($left). Nothing was switched." >&2; exit 1; }
  echo "The app's own database login is ready."
}

timer() { # every 6 hours, also catching up after the server was off; and a restore test every Sunday night
  cat > /etc/systemd/system/pt2-backup.service <<UNIT
[Unit]
Description=Project Tracker database backup
[Service]
Type=oneshot
ExecStart=/usr/bin/env bash $NEW/local-db.sh backup
UNIT
  cat > /etc/systemd/system/pt2-backup.timer <<'UNIT'
[Unit]
Description=Project Tracker database backup every 6 hours
[Timer]
OnCalendar=*-*-* 00/6:20:00
Persistent=true
[Install]
WantedBy=timers.target
UNIT
  cat > /etc/systemd/system/pt2-restore-test.service <<UNIT
[Unit]
Description=Project Tracker: does the newest backup restore?
[Service]
Type=oneshot
Nice=10
ExecStart=/usr/bin/env bash $NEW/local-db.sh restore-test
UNIT
  cat > /etc/systemd/system/pt2-restore-test.timer <<'UNIT'
[Unit]
Description=Project Tracker restore test every Sunday night
[Timer]
OnCalendar=Sat *-*-* 21:40:00 UTC
[Install]
WantedBy=timers.target
UNIT
  cat > /etc/systemd/system/pt2-daily-check.service <<UNIT
[Unit]
Description=Project Tracker daily security check
[Service]
Type=oneshot
ExecStart=/usr/bin/env bash $NEW/daily-check.sh
UNIT
  cat > /etc/systemd/system/pt2-daily-check.timer <<'UNIT'
[Unit]
Description=Project Tracker security check every morning
[Timer]
OnCalendar=*-*-* 02:40:00 UTC
Persistent=true
[Install]
WantedBy=timers.target
UNIT
  systemctl daemon-reload; systemctl enable --now pt2-backup.timer pt2-restore-test.timer pt2-daily-check.timer >/dev/null 2>&1; echo "Backups run every 6 hours, a restore test every week, a security check every morning."
}

stop_old() { # the earlier site stops and stays off: the server starts everything in /opt/pt at boot, so it is taken out of that list
  local off=(web api meetbot redis); [ ! -e "$NEW/db-local" ] || off+=(cloudsql)
  { echo "# Made by local-db.sh: these stay off. Delete this file and run docker compose up -d to bring them back."; echo "services:"
    sed -n -e 's/^  caddy: { depends_on: !reset \[\], /  caddy: { /' -e 's/^  caddy: { /  caddy: { depends_on: !reset [], /p' "$OLD/docker-compose.override.yml" 2>/dev/null | grep . || echo "  caddy: { depends_on: !reset [] }"; for s in "${off[@]}"; do echo "  $s: { profiles: [earlier-site] }"; done; grep '^networks: { pt2-front:' "$OLD/docker-compose.override.yml" 2>/dev/null || true; } > "$OLD/docker-compose.override.yml.new"
  (cd "$OLD" && docker compose -f docker-compose.yml -f docker-compose.override.yml.new config --services) > /tmp/left
  grep -qx caddy /tmp/left && ! grep -qx api /tmp/left || { rm -f "$OLD/docker-compose.override.yml.new"; echo "Could not take the earlier site out of the start list." >&2; exit 1; }
  (cd "$OLD" && docker compose stop "${off[@]}"); mv "$OLD/docker-compose.override.yml.new" "$OLD/docker-compose.override.yml"
  echo "The earlier site is off and stays off after a restart. Its files and settings are kept."
}

case "$1" in export-old) export_old;; move) move;; backup) backup;; restore-test) restore_test;; roles) roles;; timer) timer;; stop-old) stop_old;; *) echo "Unknown command" >&2; exit 1;; esac
