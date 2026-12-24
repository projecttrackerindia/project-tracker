#!/usr/bin/env bash
# Prints a one-time key that lets the owner's sign-in add a passkey, for 15 minutes. Needed for the very first passkey, and when all are lost.
#   ./deploy/side-by-side/owner-key.sh         a key for one more passkey
#   ./deploy/side-by-side/owner-key.sh reset   first forgets every passkey, recovery code and sign-in of the owner, then the same
# Type it into the page that asks for it, and nowhere else. Don't send it to anyone.
set -euo pipefail
MODE="${1:-}"
case "$MODE" in ""|reset) ;; *) echo "Say nothing, or reset" >&2; exit 1;; esac
. "$(dirname "${BASH_SOURCE[0]}")/cloud.sh"
on_vm "sudo bash /opt/pt2/on-server.sh job pt2-owner-key 120 owner-key $MODE" </dev/null | grep -E '^[A-Z0-9]{4}(-[A-Z0-9]{4}){4}$' || { echo "That didn't work. Is the newest release live?" >&2; exit 1; }
