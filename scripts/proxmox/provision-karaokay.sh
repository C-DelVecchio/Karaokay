#!/usr/bin/env bash
# Provisions a Karaokay host inside an unprivileged Debian 12/13 LXC (docs/self-hosting.md §4).
# Run as root inside the container, usually via scripts/proxmox/create-karaokay-lxc.sh.
# Idempotent: re-running reuses the stored database password and rewrites the env/unit files.
set -euo pipefail

log() {
  printf '[karaokay] %s\n' "$*"
}

die() {
  printf '[karaokay] error: %s\n' "$*" >&2
  exit 1
}

# Prints the answer on stdout; the prompt itself goes to stderr so callers can capture the value.
# Without a terminal (for example under pct exec) the default/env-provided value is used.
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

if [ "$(id -u)" -ne 0 ]; then
  die "run this provisioner as root inside the Karaokay LXC"
fi

export DEBIAN_FRONTEND=noninteractive

log "Installing base packages"
apt-get update
apt-get install -y --no-install-recommends \
  ca-certificates \
  curl \
  ffmpeg \
  gnupg \
  openssl \
  postgresql \
  python3 \
  python3-venv \
  sudo \
  ufw

# ---------------------------------------------------------------------------
# Microsoft package repository + ASP.NET Core 10 runtime
# ---------------------------------------------------------------------------
# shellcheck disable=SC1091
. /etc/os-release
debian_major="${VERSION_ID%%.*}"
debian_codename="${VERSION_CODENAME:-}"
[ -n "$debian_major" ] || die "could not detect the Debian major version from /etc/os-release"
[ -n "$debian_codename" ] || die "could not detect the Debian codename from /etc/os-release"

log "Adding Microsoft package repository for Debian ${debian_major} (${debian_codename})"
install -d -m 0755 /etc/apt/keyrings
microsoft_key_tmp="$(mktemp)"
curl -fsSL https://packages.microsoft.com/keys/microsoft.asc -o "$microsoft_key_tmp"
gpg --dearmor --yes --output /etc/apt/keyrings/microsoft-prod.gpg "$microsoft_key_tmp"
rm -f "$microsoft_key_tmp"
cat > /etc/apt/sources.list.d/microsoft-prod.list <<EOF
deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/microsoft-prod.gpg] https://packages.microsoft.com/debian/${debian_major}/prod ${debian_codename} main
EOF
apt-get update
apt-get install -y --no-install-recommends aspnetcore-runtime-10.0

# ---------------------------------------------------------------------------
# Deno 2.3+ (yt-dlp player-challenge runtime)
# ---------------------------------------------------------------------------
log "Installing Deno system-wide"
deno_installer="$(mktemp)"
curl -fsSL https://deno.land/install.sh -o "$deno_installer"
DENO_INSTALL=/usr/local sh "$deno_installer"
rm -f "$deno_installer"
deno_bin=/usr/local/bin/deno
[ -x "$deno_bin" ] || die "Deno was not installed to ${deno_bin}"
deno_version="$("$deno_bin" --version | head -n 1 | awk '{ print $2 }')"
if ! dpkg --compare-versions "$deno_version" ge "2.3.0"; then
  die "Deno 2.3+ is required but ${deno_version} was installed"
fi

# ---------------------------------------------------------------------------
# Service user, directories, and the yt-dlp virtual environment
# ---------------------------------------------------------------------------
log "Creating the karaokay service user and directories"
if ! getent group karaokay >/dev/null 2>&1; then
  groupadd --system karaokay
fi
if ! id -u karaokay >/dev/null 2>&1; then
  useradd --system --gid karaokay --create-home --home-dir /var/lib/karaokay --shell /usr/sbin/nologin karaokay
fi

install -d -o root -g root -m 0755 /opt/karaokay /opt/karaokay/app
install -d -o karaokay -g karaokay -m 0755 \
  /opt/karaokay/media \
  /opt/karaokay/media/library \
  /opt/karaokay/ytdlp-cache \
  /opt/karaokay/yt-dlp

# pip is never run as root: the venv is created and upgraded as the karaokay user.
if [ ! -x /opt/karaokay/yt-dlp/bin/python ]; then
  log "Creating the yt-dlp virtual environment as karaokay"
  sudo -u karaokay python3 -m venv /opt/karaokay/yt-dlp
fi
log "Installing/upgrading yt-dlp as karaokay"
sudo -u karaokay /opt/karaokay/yt-dlp/bin/pip install --upgrade --quiet yt-dlp

# ---------------------------------------------------------------------------
# PostgreSQL: loopback-only, generated password, idempotent role/database
# ---------------------------------------------------------------------------
log "Configuring PostgreSQL (loopback only)"
systemctl enable postgresql
systemctl start postgresql

pg_version="$(pg_lsclusters -h | awk 'NR == 1 { print $1 }')"
pg_cluster="$(pg_lsclusters -h | awk 'NR == 1 { print $2 }')"
[ -n "$pg_version" ] || die "no PostgreSQL cluster was found"
pg_major="${pg_version%%.*}"
if [ "$pg_major" -lt 15 ]; then
  die "PostgreSQL 15+ is required but ${pg_version} was installed"
fi

pg_conf="/etc/postgresql/${pg_version}/${pg_cluster}/postgresql.conf"
[ -f "$pg_conf" ] || die "expected PostgreSQL config at ${pg_conf}"
if grep -Eq "^[[:space:]]*listen_addresses[[:space:]]*=" "$pg_conf"; then
  sed -i "s|^[[:space:]]*listen_addresses[[:space:]]*=.*|listen_addresses = 'localhost'|" "$pg_conf"
else
  printf "\nlisten_addresses = 'localhost'\n" >>"$pg_conf"
fi
systemctl restart postgresql

env_dir=/etc/karaokay
env_file="${env_dir}/karaokay.env"
install -d -o root -g karaokay -m 0750 "$env_dir"

stored_password=""
stored_public_base_url=""
stored_npm_ip=""
if [ -f "$env_file" ]; then
  stored_password="$(sed -n 's|^ConnectionStrings__Karaokay=.*Password=\([^;]*\).*|\1|p' "$env_file" | head -n 1)"
  stored_public_base_url="$(sed -n 's|^PublicBaseUrl=||p' "$env_file" | head -n 1)"
  stored_npm_ip="$(sed -n 's|^ForwardedHeaders__KnownProxies__0=||p' "$env_file" | head -n 1)"
fi

if [ -n "$stored_password" ]; then
  db_password="$stored_password"
else
  db_password="$(openssl rand -hex 24)"
  log "Generated a new PostgreSQL password (stored only in ${env_file})"
fi

public_base_url="$(ask "Public base URL (absolute https origin)" "${PUBLIC_BASE_URL:-${stored_public_base_url:-https://karaokay.delvserv.duckdns.org}}")"
[ -n "$public_base_url" ] || die "a public base URL is required"
public_base_url="${public_base_url%/}"

npm_ip="$(ask "NPM LXC IP allowed to reach port 5255" "${NPM_LXC_IP:-$stored_npm_ip}")"
[ -n "$npm_ip" ] || die "the NPM LXC IP is required (set NPM_LXC_IP or run interactively)"

proxmox_ip="$(ask "Optional Proxmox host IP for local health checks (blank to skip)" "${PROXMOX_HOST_IP:-}")"

log "Writing ${env_file}"
tmp_dir="$(mktemp -d)"
cleanup() {
  rm -rf "$tmp_dir"
}
trap cleanup EXIT

env_tmp="${tmp_dir}/karaokay.env"
cat >"$env_tmp" <<EOF
ASPNETCORE_URLS=http://0.0.0.0:5255
ASPNETCORE_ENVIRONMENT=selfhost
ConnectionStrings__Karaokay=Host=127.0.0.1;Port=5432;Database=karaokay;Username=karaokay;Password=${db_password}
PublicBaseUrl=${public_base_url}
Cors__AllowedOrigins__0=${public_base_url}
MediaRoot=/opt/karaokay/media/library
YtDlp__CacheDirectory=/opt/karaokay/ytdlp-cache
YtDlp__ExecutablePath=/opt/karaokay/yt-dlp/bin/yt-dlp
Features__EnableYouTubeIngestion=true
ForwardedHeaders__KnownProxies__0=${npm_ip}
EOF
install -m 0640 -o root -g karaokay "$env_tmp" "$env_file"

role_exists="$(sudo -u postgres psql -tAc "SELECT 1 FROM pg_roles WHERE rolname = 'karaokay'")"
if [ "$role_exists" != "1" ]; then
  log "Creating the karaokay PostgreSQL role"
  sudo -u postgres psql -v ON_ERROR_STOP=1 -c "CREATE ROLE karaokay LOGIN PASSWORD '${db_password}'"
else
  sudo -u postgres psql -v ON_ERROR_STOP=1 -c "ALTER ROLE karaokay WITH LOGIN PASSWORD '${db_password}'"
fi

database_exists="$(sudo -u postgres psql -tAc "SELECT 1 FROM pg_database WHERE datname = 'karaokay'")"
if [ "$database_exists" != "1" ]; then
  log "Creating the karaokay database"
  sudo -u postgres createdb --owner karaokay karaokay
else
  sudo -u postgres psql -v ON_ERROR_STOP=1 -c "ALTER DATABASE karaokay OWNER TO karaokay"
fi

PGPASSWORD="$db_password" psql -h 127.0.0.1 -U karaokay -d karaokay -tAc "SELECT 1" >/dev/null

# ---------------------------------------------------------------------------
# Firewall: only NPM may reach Kestrel; PostgreSQL stays on loopback
# ---------------------------------------------------------------------------
log "Configuring ufw"
ufw --force default deny incoming
ufw --force default allow outgoing
ufw --force allow from "$npm_ip" to any port 5255 proto tcp
if [ -n "$proxmox_ip" ]; then
  ufw --force allow from "$proxmox_ip" to any port 5255 proto tcp
fi
ufw --force enable

# ---------------------------------------------------------------------------
# systemd unit (kept byte-identical to scripts/proxmox/karaokay-api.service)
# ---------------------------------------------------------------------------
log "Installing karaokay-api.service"
unit_tmp="${tmp_dir}/karaokay-api.service"
cat >"$unit_tmp" <<'KARAOKAY_API_UNIT'
# karaokay-api.service begin
[Unit]
Description=Karaokay API and web client
Wants=network-online.target
After=network-online.target

[Service]
User=karaokay
Group=karaokay
WorkingDirectory=/opt/karaokay/app
EnvironmentFile=/etc/karaokay/karaokay.env
ExecStart=/usr/bin/dotnet /opt/karaokay/app/Karaokay.Api.dll
Restart=always
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
ReadWritePaths=/opt/karaokay/media /opt/karaokay/ytdlp-cache
ProtectKernelTunables=true
ProtectKernelModules=true
ProtectControlGroups=true
RestrictSUIDSGID=true
LockPersonality=true

[Install]
WantedBy=multi-user.target
# karaokay-api.service end
KARAOKAY_API_UNIT

systemd-analyze verify "$unit_tmp" || die "systemd-analyze verify rejected the unit"
install -m 0644 -o root -g root "$unit_tmp" /etc/systemd/system/karaokay-api.service
systemctl daemon-reload
systemctl enable karaokay-api.service

cat <<EOF

Karaokay provisioning complete.

  Service:    karaokay-api (enabled; deploy the app before it is started)
  Env file:   ${env_file} (0640 root:karaokay)
  Public URL: ${public_base_url}
  Firewall:   5255/tcp only from ${npm_ip}
  Database:   PostgreSQL ${pg_version} on 127.0.0.1:5432

Next steps:
  1. From your workstation: scripts/deploy-selfhost.sh root@<lxc-ip>
  2. Point Nginx Proxy Manager at http://<lxc-ip>:5255 with websockets ON and a
     Let's Encrypt certificate. See docs/self-hosting.md §5.
EOF
