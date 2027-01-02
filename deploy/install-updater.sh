#!/usr/bin/env bash
# Install the host updater. Run as root from the repository checkout.
set -Eeuo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
[[ $EUID -eq 0 ]] || { echo "Run as root" >&2; exit 1; }
install -d -m 1777 var/update
chmod 755 update-app.sh
install -m 644 workforce-update.service /etc/systemd/system/workforce-update.service
install -m 644 workforce-update.path /etc/systemd/system/workforce-update.path
systemctl daemon-reload
systemctl enable --now workforce-update.path
echo "Updater installed. Use Settings → Update app after the next container start."
echo "This script does not change deploy/.env or deploy/docker-compose.override.yml."
