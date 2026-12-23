#!/usr/bin/env bash
# Read only: lists what exists in the Google Cloud account and how much the earlier site is used. Changes nothing, prints no secret.
set -uo pipefail
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null)}"
G=(gcloud --project "$PROJECT_ID" --quiet)
say() { printf '\n## %s\n' "$1"; }
say "Projects with billing"; for p in $(gcloud projects list --format='value(projectId)'); do printf '%s billing=%s\n' "$p" "$(gcloud billing projects describe "$p" --format='value(billingEnabled)' 2>/dev/null)"; done
say "Servers"; "${G[@]}" compute instances list --format='csv[no-heading](name,zone.basename(),machineType.basename(),status)'
say "Disks"; "${G[@]}" compute disks list --format='csv[no-heading](name,sizeGb,type.basename(),users.basename())'
say "Snapshots and images"; "${G[@]}" compute snapshots list --format='csv[no-heading](name,diskSizeGb,storageBytes,creationTimestamp.date())'; "${G[@]}" compute images list --no-standard-images --format='value(name,diskSizeGb)'
say "Addresses"; "${G[@]}" compute addresses list --format='csv[no-heading](name,address,status)'
say "Databases"; "${G[@]}" sql instances list --format='csv[no-heading](name,settings.tier,settings.dataDiskSizeGb,settings.backupConfiguration.backupRetentionSettings.retainedBackups,settings.backupConfiguration.pointInTimeRecoveryEnabled)'; "${G[@]}" sql databases list --instance pt-db --format='value(name)' | xargs
say "Buckets"; for b in $("${G[@]}" storage buckets list --format='value(name)'); do printf '%s %s\n' "$b" "$(gcloud storage du -s --readable-sizes "gs://$b" 2>/dev/null | awk '{print $1}')"; done
say "Image stores"; "${G[@]}" artifacts repositories list --format='csv[no-heading](name.basename(),sizeBytes,updateTime.date())' 2>/dev/null
say "Cloud Run and schedules"; "${G[@]}" run services list --format='value(metadata.name)' 2>/dev/null; "${G[@]}" scheduler jobs list --location asia-south1 --format='value(name.basename(),schedule)' 2>/dev/null
say "Secrets: name, live versions, made"; for s in $("${G[@]}" secrets list --format='value(name)'); do printf '%s %s %s\n' "$s" "$("${G[@]}" secrets versions list "$s" --filter='state!=DESTROYED' --format='value(name)' | wc -l)" "$("${G[@]}" secrets describe "$s" --format='value(createTime.date())')"; done
say "Earlier site: use"
"${G[@]}" compute ssh pt-app --zone asia-south1-a --command 'sudo bash -s' <<'REMOTE' 2>/dev/null
c=$(grep -h '^ConnectionStrings__Default=' /opt/pt/api.env | tail -1 | cut -d= -f2-)
v() { tr ';' '\n' <<<"$c" | grep -i "^ *$1=" | head -1 | cut -d= -f2-; }
u=$(v Username); [ -n "$u" ] || u=$(v 'User Id')
export PGPASSWORD="$(v Password)" PGOPTIONS='-c default_transaction_read_only=on'
net=$(docker inspect pt-caddy-1 --format '{{range $k,$v := .NetworkSettings.Networks}}{{$k}}{{"\n"}}{{end}}' | head -1)
docker run --rm -i --network "$net" -e PGPASSWORD -e PGOPTIONS mirror.gcr.io/library/postgres:18-alpine psql -h cloudsql -U "$u" -d projectmanagement -At -F ' | ' 2>&1 <<'SQL'
select 'people', count(*), 'signed in last 30 days', count(*) filter (where "LastLoginAt" > now() - interval '30 days') from "Users";
select 'workspace', left(t."Name", 40), 'people ' || (select count(*) from "TenantMembers" m where m."TenantId" = t."Id"), 'last sign-in ' || coalesce((select max(u."LastLoginAt")::date::text from "TenantMembers" m join "Users" u on u."Id" = m."UserId" where m."TenantId" = t."Id"), 'never'), 'items ' || (select count(*) from "WorkItems" w where w."TenantId" = t."Id") from "Tenants" t order by t."CreatedAt" limit 60;
SQL
docker image rm mirror.gcr.io/library/postgres:18-alpine >/dev/null 2>&1
REMOTE
