#!/usr/bin/env bash
# Runs on the server as root, at every start (pt2-firewall.service, made by on-server.sh). Free; Docker's own rules are left alone.
#   firewall.sh on      1. Only the API reaches Google's metadata server, which hands out the server's own identity.
#                       2. Limits for connections from one address. Caddy itself has no such limits without an add-on.
#   firewall.sh off     removes all of it
# About the limits: a whole office shares one address, so they are far above what 500 people need (a browser uses 1 or 2 lasting
# connections). Above them, extra connections are dropped until it is calmer; nobody is ever banned.
set -euo pipefail
OPEN="${OPEN:-1500}" NEW_PER_SECOND="${NEW_PER_SECOND:-60}" NEW_AT_ONCE="${NEW_AT_ONCE:-1200}"
ipt() { iptables -w 10 "$@"; }
while ipt -D DOCKER-USER -j PT2 2>/dev/null; do :; done
ipt -F PT2 2>/dev/null || true; ipt -X PT2 2>/dev/null || true
[ "${1:-}" = on ] || { echo "Our firewall rules are off."; exit 0; }

OUTSIDE=$(awk '$2=="00000000" && $8=="00000000"{print $1; exit}' /proc/net/route); [ -n "$OUTSIDE" ] || { echo "No network to the outside was found." >&2; exit 1; }
ipt -N PT2
# The earlier site's own database connection needs the metadata server, so this waits until that site is off (cheap.sh).
if grep -qs '^  cloudsql: { profiles: \[earlier-site\] }' /opt/pt/docker-compose.override.yml; then
  # Only web ports: the same address answers name look-ups on port 53, which everything needs.
  ipt -A PT2 ! -i pt2-out -d 169.254.169.254 -p tcp -m multiport --dports 80,443 -j REJECT --reject-with tcp-reset
fi
ipt -A PT2 -i "$OUTSIDE" -p tcp --syn -m multiport --dports 80,443 -m connlimit --connlimit-above "$OPEN" --connlimit-mask 32 -j DROP
for proto in tcp udp; do
  ipt -A PT2 -i "$OUTSIDE" -p "$proto" -m multiport --dports 80,443 -m conntrack --ctstate NEW \
    -m hashlimit --hashlimit-name "pt2-$proto" --hashlimit-mode srcip --hashlimit-above "$NEW_PER_SECOND/second" --hashlimit-burst "$NEW_AT_ONCE" -j DROP
done
ipt -I DOCKER-USER -j PT2
echo "Our firewall rules are on."
