# shellcheck shell=bash
# Read by the other scripts here: the project, the server, and how to reach it. Where the server is gets looked up, not written down.
PROJECT_ID="${PROJECT_ID:-$(gcloud config get-value project 2>/dev/null || true)}"
[ -n "$PROJECT_ID" ] && [ "$PROJECT_ID" != "(unset)" ] || { echo "Set PROJECT_ID first, e.g. PROJECT_ID=my-project $0" >&2; exit 1; }
G=(gcloud --project "$PROJECT_ID" --quiet); VM=pt-app
ZONE="${ZONE:-$("${G[@]}" compute instances list --filter="name=$VM" --format='value(zone.basename())' </dev/null | head -1)}"
[ -n "$ZONE" ] || { echo "Could not find the server $VM in project $PROJECT_ID." >&2; exit 1; }
# shellcheck disable=SC2034
REGION=${ZONE%-*}
# How to reach the server: "off" is straight to its address, "on" is through Google's tunnel (IAP), which needs no SSH port open to the
# internet. Switch it for good with  echo on > ~/.pt-iap  or for one command with PT_IAP=on in front. See docs/RUNBOOK.md, "Close SSH".
TUNNEL=(); [ "${PT_IAP:-$(cat "$HOME/.pt-iap" 2>/dev/null || echo off)}" != on ] || TUNNEL=(--tunnel-through-iap)
on_vm() { "${G[@]}" compute ssh "$VM" --zone "$ZONE" "${TUNNEL[@]}" --command "$1"; }
to_vm() { "${G[@]}" compute scp --zone "$ZONE" "${TUNNEL[@]}" "$@" "$VM":/tmp/; }
update_scripts() { # only these scripts for the server; how the containers are put together changes with go-live.sh alone
  local f; for f in "$@"; do on_vm "sudo test -s /opt/pt2/$f" || { echo "Run go-live.sh first." >&2; exit 1; }; done
  to_vm "$@"; on_vm "cd /tmp && sudo mv $* /opt/pt2/"
}
upload() { # everything the server needs, always together
  local files=(docker-compose.yml docker-compose.db.yml Caddyfile.app Caddyfile.site Caddyfile.log on-server.sh local-db.sh firewall.sh daily-check.sh)
  to_vm "${files[@]}"
  on_vm "sudo mkdir -p /opt/pt2 && sudo chmod 700 /opt/pt2 && cd /tmp && sudo mv ${files[*]} /opt/pt2/"
}
