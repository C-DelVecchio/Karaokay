#!/usr/bin/env bash
# Creates (or reuses) an unprivileged Debian 12/13 LXC on Proxmox VE, pushes the provisioner into
# it, and runs it (docs/self-hosting.md §3). Run as root on the Proxmox host.
# Re-running against an existing CTID skips creation, re-pushes the provisioner, and re-runs it.
set -euo pipefail

log() {
  printf '[karaokay] %s\n' "$*"
}

die() {
  printf '[karaokay] error: %s\n' "$*" >&2
  exit 1
}

usage() {
  cat <<'EOF'
Usage: create-karaokay-lxc.sh [--provisioner PATH]

Run on the Proxmox VE host as root. Downloads the Debian template if needed, creates an
unprivileged container, copies the provisioner in, and runs it. Safe to re-run against an
existing container ID.

  --provisioner PATH   Local path to provision-karaokay.sh (defaults to this script's directory)
EOF
}

ask() {
  local label="$1"
  local default_value="${2:-}"
  local answer=""
  if [ -t 0 ]; then
    if [ -n "$default_value" ]; then
      read -r -p "${label} [${default_value}]: " answer || answer=""
    else
      read -r -p "${label}: " answer || answer=""
    fi
  fi
  printf '%s' "${answer:-$default_value}"
}

read_root_password() {
  local first=""
  local second=""
  while true; do
    read -r -s -p "Root password for the container: " first || first=""
    printf '\n' >&2
    read -r -s -p "Repeat root password: " second || second=""
    printf '\n' >&2
    if [ -z "$first" ]; then
      printf 'Password must not be empty.\n' >&2
      continue
    fi
    if [ "$first" != "$second" ]; then
      printf 'Passwords do not match.\n' >&2
      continue
    fi
    printf '%s' "$first"
    return 0
  done
}

provisioner=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --provisioner)
      [ "$#" -ge 2 ] || die "--provisioner requires a path"
      provisioner="$2"
      shift 2
      ;;
    --provisioner=*)
      provisioner="${1#*=}"
      shift
      ;;
    -h | --help)
      usage
      exit 0
      ;;
    *)
      printf 'Unknown argument: %s\n' "$1" >&2
      usage >&2
      exit 2
      ;;
  esac
done

[ "$(id -u)" -eq 0 ] || die "run this script as root on the Proxmox VE host"
command -v pct >/dev/null 2>&1 || die "pct not found; run this on a Proxmox VE host"
command -v pveam >/dev/null 2>&1 || die "pveam not found; run this on a Proxmox VE host"

if [ -z "$provisioner" ]; then
  provisioner="$(dirname "$0")/provision-karaokay.sh"
fi
[ -f "$provisioner" ] || die "provisioner not found at ${provisioner}"

log "Collecting container settings (press Enter to accept the default)"
ctid="$(ask "Container ID (CTID)" "120")"
ct_hostname="$(ask "Container hostname" "karaokay")"
ct_ip="$(ask "Container IP/CIDR" "10.0.0.120/24")"
gateway="$(ask "Gateway" "10.0.0.1")"
dns="$(ask "DNS server" "1.1.1.1")"
cores="$(ask "CPU cores" "2")"
memory="$(ask "Memory (MiB)" "2048")"
disk="$(ask "Root disk size (GiB)" "8")"
storage="$(ask "Root storage" "local-lvm")"
template_storage="$(ask "Template storage" "local")"
bridge="$(ask "Network bridge" "vmbr0")"
public_base_url="$(ask "Public base URL (blank keeps the stored value; first run uses the provisioner default)" "")"

npm_ip=""
if [ -n "${NPM_LXC_IP:-}" ]; then
  npm_ip="$NPM_LXC_IP"
else
  npm_ip="$(ask "NPM LXC IP allowed to reach port 5255 (blank keeps the value already stored in the container; required on first run)" "")"
fi

root_password=""
if [ -n "${CT_ROOT_PASSWORD:-}" ]; then
  root_password="$CT_ROOT_PASSWORD"
else
  [ -t 0 ] || die "set CT_ROOT_PASSWORD when stdin is not a terminal"
  root_password="$(read_root_password)"
fi

default_template="$(pveam available --section system 2>/dev/null | awk '$2 ~ /^debian-12-standard_/ { print $2 }' | sort -V | tail -n 1 || true)"
template_name="$(ask "Debian template" "${default_template:-debian-12-standard}")"
[ -n "$template_name" ] || die "no Debian template selected; run 'pveam update' and retry"

template_ref="${template_storage}:vztmpl/${template_name}"
log "Ensuring template ${template_name} is downloaded"
template_present=0
if pveam list "$template_storage" | awk '{ print $1 }' | grep -Fxq "$template_ref"; then
  template_present=1
fi
if [ "$template_present" -eq 0 ]; then
  pveam update
  pveam download "$template_storage" "$template_name"
fi

if pct status "$ctid" >/dev/null 2>&1; then
  log "Container ${ctid} already exists; skipping creation"
else
  log "Creating unprivileged container ${ctid} (${ct_hostname})"
  pct create "$ctid" "$template_ref" \
    --hostname "$ct_hostname" \
    --unprivileged 1 \
    --cores "$cores" \
    --memory "$memory" \
    --swap "$memory" \
    --rootfs "${storage}:${disk}" \
    --net0 "name=eth0,bridge=${bridge},ip=${ct_ip},gw=${gateway}" \
    --nameserver "$dns" \
    --onboot 1 \
    --password "$root_password"
fi

if [ "$(pct status "$ctid")" != "status: running" ]; then
  log "Starting container ${ctid}"
  pct start "$ctid"
fi

log "Waiting for container ${ctid} to accept commands"
container_ready=0
for _ in $(seq 1 60); do
  if pct exec "$ctid" -- true >/dev/null 2>&1; then
    container_ready=1
    break
  fi
  sleep 2
done
[ "$container_ready" -eq 1 ] || die "container ${ctid} did not become ready"

log "Pushing the provisioner into the container"
pct push "$ctid" "$provisioner" /root/provision-karaokay.sh
pct exec "$ctid" -- chmod 0755 /root/provision-karaokay.sh

log "Running the provisioner inside container ${ctid}"
# Forward only answers the operator actually gave: an unset variable lets the provisioner keep a
# value already stored in the container (or apply its own default on the first run).
provision_env=()
if [ -n "$public_base_url" ]; then
  provision_env+=("PUBLIC_BASE_URL=$public_base_url")
fi
if [ -n "$npm_ip" ]; then
  provision_env+=("NPM_LXC_IP=$npm_ip")
fi
if [ "${#provision_env[@]}" -gt 0 ]; then
  pct exec "$ctid" -- env "${provision_env[@]}" bash /root/provision-karaokay.sh
else
  pct exec "$ctid" -- bash /root/provision-karaokay.sh
fi

cat <<EOF

Container ${ctid} is ready.

  Address:    ${ct_ip}
  Provisioner: completed inside the container
  NPM target: http://${ct_ip%/*}:5255 (websockets ON, Let's Encrypt)

Next: deploy the application with scripts/deploy-selfhost.sh root@<lxc-ip> and finish the
Nginx Proxy Manager setup in docs/self-hosting.md §5.
EOF
