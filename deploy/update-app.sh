#!/usr/bin/env bash
# Host-side updater. Triggered by systemd when the app writes request.json.
# Never edits deploy/.env or deploy/docker-compose.override.yml.
set -Eeuo pipefail

ROOT=/home/oriokie/apps/workforce
DEPLOY="$ROOT/deploy"
STATE="$DEPLOY/var/update"
REQUEST="$STATE/request.json"
STATUS="$STATE/status.json"
LOG="$STATE/update.log"
IMAGE=ghcr.io/oriokie/wfh:latest
ROLLBACK=ghcr.io/oriokie/wfh:rollback

mkdir -p "$STATE"
touch "$LOG"
exec >>"$LOG" 2>&1

write_status() {
  local state=$1 action=$2 message=$3
  local rollback=""
  [[ -f "$STATE/rollback-sha" ]] && rollback=$(cat "$STATE/rollback-sha")
  python3 - "$STATUS" "$state" "$action" "$message" "$rollback" <<'PY'
import json,sys
path,state,action,message,rollback=sys.argv[1:]
json.dump({"State":state,"Action":action,"Message":message,"Log":"","RollbackSha":rollback or None}, open(path,"w"), indent=2)
PY
}

die() { write_status failed "${ACTION:-}" "$*"; echo "ERROR: $*"; exit 1; }

[[ -f "$REQUEST" ]] || exit 0
ACTION=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1])).get("action",""))' "$REQUEST")
rm -f "$REQUEST"
[[ "$ACTION" == update || "$ACTION" == rollback ]] || die "Unknown action"

echo "=== $(date -u +%FT%TZ) $ACTION ==="
write_status running "$ACTION" "Working"

cd "$ROOT"
if [[ "$ACTION" == rollback ]]; then
  docker image inspect "$ROLLBACK" >/dev/null 2>&1 || die "No rollback image is available"
  docker tag "$ROLLBACK" "$IMAGE"
  (cd "$DEPLOY" && docker compose up -d)
  write_status done rollback "Rolled back to the previous image"
  echo "Rollback complete"
  exit 0
fi

git rev-parse --is-inside-work-tree >/dev/null || die "Not a git checkout"
git fetch origin main
git pull --ff-only origin main

if docker image inspect "$IMAGE" >/dev/null 2>&1; then
  docker tag "$IMAGE" "$ROLLBACK"
  docker image inspect "$IMAGE" --format '{{index .RepoDigests 0}}{{.Id}}' >/dev/null
  git -C "$ROOT" rev-parse --short HEAD > "$STATE/previous-sha" || true
  docker image inspect "$ROLLBACK" --format '{{.Id}}' | cut -c8-19 > "$STATE/rollback-sha"
fi

SHA=$(git rev-parse --short HEAD)
BUILT=$(date -u +%FT%TZ)
docker build -f deploy/Dockerfile \
  --build-arg "GIT_SHA=$SHA" --build-arg "BUILT_AT=$BUILT" \
  -t "$IMAGE" -t "ghcr.io/oriokie/wfh:$SHA" "$ROOT"
echo "$SHA" > "$STATE/current-sha"
(cd "$DEPLOY" && docker compose up -d)

url="http://127.0.0.1:$(sed -n 's/^WEB_PORT=//p' "$DEPLOY/.env" | tail -1 | tr -d "'\"")/health/ready"
for _ in $(seq 60); do
  if curl -fsS --max-time 5 -o /dev/null "$url" 2>/dev/null; then
    write_status done update "Updated to $SHA"
    echo "Update complete $SHA"
    exit 0
  fi
  sleep 2
done
die "The new container did not become ready"
