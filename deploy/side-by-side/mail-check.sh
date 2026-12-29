#!/usr/bin/env bash
# Read only: were the new app's latest emails sent? Shows the time, the receiving domain, tries and the error. Never an address or a code.
set -uo pipefail
# shellcheck source=cloud.sh
. "$(dirname "${BASH_SOURCE[0]}")/cloud.sh"
on_vm 'sudo bash -s' <<'REMOTE'
f=/opt/pt2/api.env
echo "Server: $(grep -h '^Smtp__Host=' $f | cut -d= -f2-):$(grep -h '^Smtp__Port=' $f | cut -d= -f2-)  From: $(grep -h '^Smtp__From=' $f | cut -d= -f2-)  Password length: $(grep -h '^Smtp__Password=' $f | cut -d= -f2- | tr -d "'\n" | wc -c)"
docker exec -i -e PGOPTIONS='-c default_transaction_read_only=on' pt2-pt2-db-1 psql -U pt2 -d project_tracker <<'SQL'
select to_char("CreatedAt" at time zone 'Asia/Kolkata','HH24:MI:SS') asked, to_char("SentAt" at time zone 'Asia/Kolkata','HH24:MI:SS') sent, split_part("To",'@',2) to_domain, "Attempts" tries, left("LastError",160) error from "OutboxEmails" order by "CreatedAt" desc limit 8;
SQL
REMOTE
