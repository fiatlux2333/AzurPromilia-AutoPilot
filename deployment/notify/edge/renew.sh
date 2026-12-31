#!/bin/sh
set -eu
cd "$(dirname "$0")"
domain=notify.88480721.xyz
live=runtime/acme/live/$domain
active=runtime/nlb
install -d -m 755 runtime/web "$active"
install -d -m 700 runtime/acme
peer=$(sed -n 's/^NOTIFY_NLB_IP=//p' .env)
case "$peer" in ''|*[!0-9.]*) echo 'Set NOTIFY_NLB_IP to the private NLB IPv4 address' >&2; exit 1;; esac
# Only the NLB may supply a client address. Check the TCP peer even after real_ip_header.
printf 'set_real_ip_from %s;\nif ($realip_remote_addr != %s) { return 403; }\n' "$peer" "$peer" >"$active/peer.tmp"
changed=0
if ! cmp -s "$active/peer.tmp" "$active/peer.inc"; then
    install -m 644 "$active/peer.tmp" "$active/peer.inc"
    changed=1
fi
docker compose up -d gateway
if [ "${1:-}" = "--http-only" ]; then exit 0; fi

docker compose run -T --rm --no-deps certbot certonly --non-interactive --agree-tos \
    --register-unsafely-without-email --keep-until-expiring --webroot -w /web -d "$domain"
openssl x509 -in "$live/fullchain.pem" -checkend 86400 -noout
if [ "$changed" -eq 0 ] && cmp -s "$live/fullchain.pem" "$active/fullchain.pem" &&
    cmp -s "$live/privkey.pem" "$active/privkey.pem" &&
    cmp -s https.conf "$active/https.conf"; then exit 0; fi
install -m 644 "$live/fullchain.pem" "$active/fullchain.pem"
install -m 440 -g 101 "$live/privkey.pem" "$active/privkey.pem"
install -m 644 https.conf "$active/https.conf"
docker compose exec -T gateway nginx -t
docker compose exec -T gateway nginx -s reload
