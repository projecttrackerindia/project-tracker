#!/usr/bin/env bash
# One email, at a set time, to people from the earlier site who haven't signed in to the new one. The server sends it by itself.
#   ./deploy/side-by-side/moved-mail.sh check 2030-01-31T10:30+05:30 a@b.in c@d.in   shows what would happen
#   ./deploy/side-by-side/moved-mail.sh queue 2030-01-31T10:30+05:30 a@b.in c@d.in   puts them in the queue
#   ./deploy/side-by-side/moved-mail.sh cancel                                        takes back what hasn't been sent
# Nobody gets it twice, and whoever signs in before that time gets nothing.
set -euo pipefail
case "${1:-}" in check|queue|cancel) ;; *) echo "Say check, queue or cancel" >&2; exit 1;; esac
for a in "$@"; do [[ "$a" =~ ^[A-Za-z0-9@._:+-]+$ ]] || { echo "Not an address or time: $a" >&2; exit 1; }; done
# shellcheck source=cloud.sh
. "$(dirname "${BASH_SOURCE[0]}")/cloud.sh"
on_vm "sudo bash /opt/pt2/on-server.sh job pt2-moved-mail 120 moved-mail $*" </dev/null 2>/dev/null | grep -E '^(NO|TWICE|QUEUED|WOULD|[0-9]+ taken)' || { echo "That didn't work. Is the newest release live?" >&2; exit 1; }
