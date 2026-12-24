#!/usr/bin/env bash
# Runs on the server as root once a day (pt2-daily-check.timer). Changes nothing. Writes one line to Cloud Logging (log name pt2-daily),
# and sends the owner an email through the app's own outbox only when something needs a look. Names no person and no address.
#   sudo bash /opt/pt2/daily-check.sh          the check
#   sudo bash /opt/pt2/daily-check.sh show     only prints, sends nothing
set -uo pipefail
NEW=/opt/pt2; DB=pt2-pt2-db-1; CADDY=${CADDY:-pt-caddy-1}; umask 077
line=; wrong=()
say() { line+="$1=$2 "; }
bad() { wrong+=("$1"); }
hours() { local t; t=$(date -d "$(cat "$1" 2>/dev/null)" +%s 2>/dev/null) && [ -s "$1" ] && echo $((($(date +%s) - t) / 3600)) || echo none; }
over() { [ "$1" = none ] || [ "$1" -gt "$2" ]; }

b=$(hours "$NEW/last-backup"); say backup_hours "$b"; ! over "$b" 13 || bad "The database was not backed up in the last 13 hours. A backup is due every 6 hours."
r=$(hours "$NEW/last-restore-test"); say restore_test_hours "$r"
# The first test runs on the first Sunday after this was set up, so a missing one counts only after 9 days.
[ -e "$NEW/checks-since" ] || date -u +%FT%TZ > "$NEW/checks-since"
if [ "$r" != none ]; then ! over "$r" 216 || bad "No backup was test-restored in the last 9 days."
elif over "$(hours "$NEW/checks-since")" 216; then bad "No backup was ever test-restored."; fi

d=$(df -P / | awk 'NR==2{sub("%","",$5); print $5}'); say disk_percent "$d"; [ "$d" -lt 85 ] || bad "The disk is $d% full."

if [ -e /var/run/reboot-required ]; then
  days=$((($(date +%s) - $(stat -c %Y /var/run/reboot-required)) / 86400)); say reboot_waiting_days "$days"
  [ "$days" -lt 7 ] || bad "Security updates have been waiting $days days for a restart of the server."
else say reboot_waiting_days no; fi

for host in $(sed -n 's/^App__PublicUrl=https:\/\///p' "$NEW/api.env") $([ ! -e "$NEW/site-on" ] || sed -n 's/^App__PublicUrl=https:\/\/[^.]*\.//p' "$NEW/api.env"); do
  end=$(timeout 15 openssl s_client -connect 127.0.0.1:443 -servername "$host" </dev/null 2>/dev/null | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2)
  if [ -n "$end" ]; then left=$((($(date -d "$end" +%s) - $(date +%s)) / 86400)); say "certificate_days_$host" "$left"; [ "$left" -ge 14 ] || bad "The certificate of $host ends in $left days. Caddy should have renewed it at 30."
  else say "certificate_days_$host" none; bad "No certificate could be read for $host."; fi
done

# Restarts Docker had to make since yesterday, and containers that should run and don't.
now=$(docker ps -aq --filter name=pt2-pt2- --filter "name=$CADDY" | xargs -r docker inspect --format '{{.Name}} {{.Id}} {{.RestartCount}} {{.State.Running}} {{.HostConfig.RestartPolicy.Name}}')
again=0
while read -r name id count running policy; do
  [ -n "$name" ] || continue; name=${name#/}
  before=$(awk -v i="$id" '$2==i{print $3}' "$NEW/restarts" 2>/dev/null); more=$((count - ${before:-0}))
  if [ "$more" -gt 0 ]; then again=$((again + more)); bad "$name stopped and was started again $more times."; fi
  [ "$running" = true ] || [ "$policy" = no ] || { [ "$name" = pt2-pt2-site-1 ] && [ ! -e "$NEW/site-on" ]; } || bad "$name is not running."
done <<<"$now"
[ "${1:-}" = show ] || printf '%s\n' "$now" > "$NEW/restarts"
say restarts "$again"

# Refused requests in Caddy's log of the last day. Some are normal: a session that ended (401), a page someone may not open (403).
refused=$(docker logs --since 24h "$CADDY" 2>&1 | grep -F '"msg":"handled request"' | grep -oE '"status":(401|403|429)\b' | sort | uniq -c | awk '{sub(/.*:/,"",$2); print $2, $1}')
for limit in 401:3000 403:1000 429:300; do
  code=${limit%:*}; n=$(awk -v c="$code" '$1==c{print $2}' <<<"$refused"); n=${n:-0}; say "http_$code" "$n"
  [ "$n" -lt "${limit#*:}" ] || bad "$n requests were answered with $code in a day, which is unusual: someone may be trying to get in. See docs/RUNBOOK.md, Security incident."
done

if [ "${#wrong[@]}" = 0 ]; then level=NOTICE; line+="result=ok"; else level=ERROR; line+="result=look problems=${#wrong[@]}"; fi
echo "$line"; [ "${#wrong[@]}" = 0 ] || printf -- '- %s\n' "${wrong[@]}"
[ "${1:-}" != show ] || exit 0
gcloud logging write pt2-daily "$line" --severity="$level" --quiet >/dev/null 2>&1 || logger -t pt2-daily "$line"
[ "${#wrong[@]}" != 0 ] || exit 0
to=$(sed -n 's/^Platform__Admins=//p' "$NEW/api.env" | tail -1 | cut -d, -f1); [ -n "$to" ] || exit 0
q() { printf "'%s'" "${1//\'/\'\'}"; }
html="<p>The daily check of the Project Tracker server found:</p><ul>$(printf '<li>%s</li>' "${wrong[@]}")</ul><p>The steps are in docs/RUNBOOK.md. You get this email once a day until it is solved.</p>"
printf 'insert into "OutboxEmails" ("Id","To","Subject","HtmlBody","GroupKey","Data","UnsubscribeUrl","Attempts","LastError","CreatedAt") values (gen_random_uuid(),%s,%s,%s,%s,%s,%s,0,%s,now());\n' \
  "$(q "$to")" "$(q "Server check: ${#wrong[@]} to look at")" "$(q "$html")" "''" "''" "''" "''" | docker exec -i "$DB" psql -U pt2 -d project_tracker -q -v ON_ERROR_STOP=1 >/dev/null || logger -p user.err -t pt2-daily "The email could not be put in the outbox"
