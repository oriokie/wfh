#!/usr/bin/env bash
# Install or update Workforce. Run as root: bash deploy/install.sh
# Touches only the "workforce" compose project. Safe to run again.
set -Eeuo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
die() { echo "ERROR: $*" >&2; exit 1; }
get() { sed -n "s/^$1=//p" .env | tail -1 | tr -d "'\""; }
put() { sed -i "s|^$1=.*|$1=$2|" .env; }

[[ $EUID -eq 0 ]] || die "run as root"
docker compose version >/dev/null 2>&1 || die "Docker with the compose plugin is required"
[[ -f .env ]] || install -m 600 .env.example .env
chmod 600 .env

# Passwords are fixed once the database volume exists, so never replace existing ones.
for key in DB_PASSWORD DB_ROOT_PASSWORD; do
  [[ -n "$(get $key)" ]] || put $key "$(openssl rand -hex 24)"
done
if [[ -z "$(get WEB_PORT)" ]]; then
  for port in $(seq 8110 8199); do
    ss -Hltn "sport = :$port" | grep -q . || { put WEB_PORT "$port"; break; }
  done
  [[ -n "$(get WEB_PORT)" ]] || die "no free port between 8110 and 8199"
fi

guid='^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$'
for key in ENTRA_TENANT_ID ENTRA_CLIENT_ID FIRST_ADMIN; do
  [[ "$(get $key)" =~ $guid ]] || die "set $key in $PWD/.env to its GUID, then run this again"
done
[[ -n "$(get ENTRA_CLIENT_SECRET)" ]] || die "set ENTRA_CLIENT_SECRET in $PWD/.env, then run this again"

if ! docker inspect workforce-web >/dev/null 2>&1; then
  free=$(awk '/MemAvailable/ {print int($2/1024)}' /proc/meminfo)
  (( free >= 1000 )) || die "only ${free} MB of memory is available. Workforce needs about 1000 MB. Nothing was started."
fi

[[ "${SKIP_PULL:-0}" == 1 ]] || docker compose pull
docker compose up -d

url="http://127.0.0.1:$(get WEB_PORT)/health/ready"
for _ in $(seq 60); do
  if curl -fsS --max-time 5 -o /dev/null "$url" 2>/dev/null; then
    echo "Workforce is ready on 127.0.0.1:$(get WEB_PORT). For a first install, run: bash deploy/nginx-setup.sh"
    exit 0
  fi
  sleep 2
done
docker compose ps
docker compose logs --tail 60 web
die "Workforce did not become ready"
