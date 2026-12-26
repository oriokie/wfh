#!/usr/bin/env bash
# Publish Workforce over HTTPS with its own nginx server block. Run as root after install.sh.
# Writes only /etc/nginx/conf.d/$DOMAIN.conf, /var/www/workforce-acme and the certificate
# for $DOMAIN. Restores the previous file if nginx rejects the new one.
set -Eeuo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
die() { echo "ERROR: $*" >&2; exit 1; }
get() { sed -n "s/^$1=//p" .env | tail -1 | tr -d "'\""; }

[[ $EUID -eq 0 ]] || die "run as root"
[[ -f .env ]] || die "run install.sh first"
DOMAIN=$(get DOMAIN); PORT=$(get WEB_PORT)
CONF=/etc/nginx/conf.d/$DOMAIN.conf
ACME=/var/www/workforce-acme
CERT=/etc/letsencrypt/live/$DOMAIN
MARK="# managed-by: workforce"

command -v certbot >/dev/null || die "certbot is not installed"
curl -fsS --max-time 5 -o /dev/null "http://127.0.0.1:$PORT/health/ready" || die "Workforce is not answering on port $PORT"
[[ -n "$(getent ahostsv4 "$DOMAIN")" ]] || die "$DOMAIN has no DNS record yet"
nginx -t || die "nginx already reports a problem. Nothing was changed."
[[ ! -e $CONF ]] || grep -qxF "$MARK" "$CONF" || die "$CONF exists and is not ours"
others=$(grep -rlF "$DOMAIN" /etc/nginx/ | grep -vxF "$CONF" || true)
[[ -z "$others" ]] || die "another nginx file already mentions $DOMAIN: $others"

listen() { echo "    listen $1;"; [[ ! -s /proc/net/if_inet6 ]] || echo "    listen [::]:$1;"; }
http_block() {
  cat <<EOF
$MARK
map \$http_upgrade \$workforce_connection {
    default upgrade;
    ''      close;
}
server {
$(listen 80)
    server_name $DOMAIN;
    location /.well-known/acme-challenge/ { root $ACME; }
    location / { return 301 https://\$host\$request_uri; }
}
EOF
}
https_block() {
  http_block
  cat <<EOF
server {
$(listen "443 ssl")
    http2 on;
    server_name $DOMAIN;
    ssl_certificate     $CERT/fullchain.pem;
    ssl_certificate_key $CERT/privkey.pem;
    ssl_protocols TLSv1.2 TLSv1.3;

    location / {
        proxy_pass http://127.0.0.1:$PORT;
        proxy_http_version 1.1;
        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection \$workforce_connection;
        proxy_set_header Host \$host;
        proxy_set_header X-Forwarded-For \$remote_addr;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_buffering off;
        # Sign-in responses set large cookies.
        proxy_buffer_size 16k;
        proxy_buffers 8 16k;
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
    }
}
EOF
}
apply() {
  local old; old=$(mktemp)
  [[ ! -e $CONF ]] || cp "$CONF" "$old"
  "$1" > "$CONF"
  if nginx -t; then nginx -s reload; rm -f "$old"; return; fi
  if [[ -s $old ]]; then cp "$old" "$CONF"; else rm -f "$CONF"; fi
  rm -f "$old"
  die "nginx rejected the new configuration. The previous one is back in place."
}

mkdir -p "$ACME"
if [[ ! -e $CERT/fullchain.pem ]]; then
  apply http_block
  account=()
  [[ -z "${CERTBOT_EMAIL:-}" ]] || account=(-m "$CERTBOT_EMAIL")
  certbot certonly --webroot -w "$ACME" -d "$DOMAIN" --cert-name "$DOMAIN" --non-interactive \
    --agree-tos "${account[@]}" --deploy-hook "nginx -s reload" \
    || die "no certificate was issued. Check that DNS for $DOMAIN points here, then run this again."
fi
apply https_block
curl -fsS --max-time 10 --retry 3 --retry-all-errors -o /dev/null "https://$DOMAIN/health/ready" \
  || die "https://$DOMAIN did not answer from this server"
echo "https://$DOMAIN is live"
