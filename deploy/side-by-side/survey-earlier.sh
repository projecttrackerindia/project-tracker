#!/usr/bin/env bash
# Loads the earlier site's saved copy into a separate database on the server and prints counts only: no names of people, no content.
set -euo pipefail
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null)}"
gcloud --project "$PROJECT_ID" --quiet compute ssh pt-app --zone asia-south1-a --command 'sudo bash -s' <<'REMOTE'
set -euo pipefail
D=/opt/pt2/dumps/earlier-site.dump; C=pt2-pt2-db-1
[ -s "$D" ] || gcloud storage cp --quiet "gs://$(cat /opt/pt2/backup-bucket)/earlier-site/earlier-site.dump" "$D"
if ! docker exec $C psql -U pt2 -d project_tracker -Atc "select 1 from pg_database where datname='earlier'" | grep -q 1; then
  docker exec $C createdb -U pt2 earlier
  docker exec -i $C pg_restore -U pt2 -d earlier --no-owner --no-privileges < "$D" 2>/dev/null || true
fi
q() { docker exec -i $C psql -U pt2 -d earlier -At -F ' | '; }
echo "## Tables with rows"
q <<'SQL' | paste -sd' ' | fold -s -w 200
select format('select %L || ''='' || count(*) from %I having count(*) > 0;', table_name, table_name) from information_schema.tables where table_schema='public' and table_type='BASE TABLE' order by 1 \gexec
SQL
echo "## Workspaces with work"
q <<'SQL'
select left(t."Name",30), t."Type", t."Status", t."IsDeleted", 'people', (select count(*) from "TenantMembers" m where m."TenantId"=t."Id"), 'projects', (select count(*) from "Projects" p where p."TenantId"=t."Id" and not p."IsDeleted"), 'items', (select string_agg(x."ItemType"||':'||x.n, ' ') from (select "ItemType", count(*) n from "WorkItems" w where w."TenantId"=t."Id" and not w."IsDeleted" group by 1) x)
from "Tenants" t where exists (select 1 from "WorkItems" w where w."TenantId"=t."Id") or exists (select 1 from "Projects" p where p."TenantId"=t."Id") order by t."CreatedAt";
SQL
echo "## WorkItems columns"; q <<<"select string_agg(column_name || ':' || data_type, ', ' order by ordinal_position) from information_schema.columns where table_name='WorkItems';" | fold -s -w 200
REMOTE
