#!/usr/bin/env bash
# Publishes the API (Release) and builds the web client, then syncs both to a Karaokay LXC and
# restarts the service (docs/self-hosting.md §7). Run from a workstation with SSH access as root:
#
#   scripts/deploy-selfhost.sh root@<lxc-ip>
#
# The API applies EF Core migrations during startup, so restarting the service is the migrate step.
set -euo pipefail

log() {
  printf '[deploy] %s\n' "$*"
}

die() {
  printf '[deploy] error: %s\n' "$*" >&2
  exit 1
}

target="${1:-}"
if [ -z "$target" ]; then
  printf 'Usage: %s root@<lxc-ip>\n' "$0" >&2
  exit 2
fi

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd -- "${script_dir}/.." && pwd)"

command -v dotnet >/dev/null 2>&1 || die "dotnet is required on this workstation"
command -v npm >/dev/null 2>&1 || die "npm is required on this workstation"
command -v rsync >/dev/null 2>&1 || die "rsync is required on this workstation"
command -v ssh >/dev/null 2>&1 || die "ssh is required on this workstation"

work_dir="$(mktemp -d)"
cleanup() {
  rm -rf "$work_dir"
}
trap cleanup EXIT

log "Publishing the API (Release)"
dotnet publish "${repo_root}/src/apps/Karaokay.Api" -c Release -o "${work_dir}/api" \
  || die "dotnet publish failed"

log "Installing web dependencies"
npm --prefix "${repo_root}/src/clients/web" ci || die "npm ci failed"

log "Building the web client"
npm --prefix "${repo_root}/src/clients/web" run build || die "npm run build failed"

[ -d "${work_dir}/api" ] || die "publish output is missing"
[ -d "${repo_root}/src/clients/web/dist" ] || die "web build output is missing"

log "Preparing remote directories on ${target}"
ssh "$target" "mkdir -p /opt/karaokay/app /opt/karaokay/app/wwwroot" \
  || die "could not create /opt/karaokay/app on ${target}"

# The app root keeps unrelated files (and wwwroot) across deploys, so no --delete here.
log "Syncing the API publish output"
rsync -az "${work_dir}/api/" "${target}:/opt/karaokay/app/" \
  || die "rsync of the API publish output failed"

# wwwroot is owned entirely by the SPA build, so stale hashed assets are removed.
log "Syncing the web client into wwwroot"
rsync -az --delete "${repo_root}/src/clients/web/dist/" "${target}:/opt/karaokay/app/wwwroot/" \
  || die "rsync of the web client failed"

log "Fixing ownership"
ssh "$target" "chown -R karaokay:karaokay /opt/karaokay/app" \
  || die "chown failed on ${target}"

log "Restarting karaokay-api (startup applies pending EF migrations)"
ssh "$target" "systemctl restart karaokay-api" \
  || die "systemctl restart karaokay-api failed"

log "Waiting for /healthz"
deadline=$((SECONDS + 120))
while true; do
  if ssh "$target" "curl -fsS --max-time 5 http://127.0.0.1:5255/healthz >/dev/null"; then
    log "Deployment healthy: http://${target#*@}:5255/healthz"
    break
  fi

  if [ "$SECONDS" -ge "$deadline" ]; then
    ssh "$target" "journalctl -u karaokay-api -n 50 --no-pager" >&2 || true
    die "karaokay-api did not become healthy within 120 seconds"
  fi

  sleep 3
done

cat <<EOF

Deployment complete.

  Target:   ${target}
  App root: /opt/karaokay/app
  SPA:      /opt/karaokay/app/wwwroot
  Health:   http://127.0.0.1:5255/healthz (inside the container)

Nginx Proxy Manager should already forward the public https origin to this container on port 5255
with websockets enabled (docs/self-hosting.md §5).
EOF
