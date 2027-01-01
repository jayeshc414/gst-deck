#!/usr/bin/env bash
# Starts the demo's image as Render's free plan does, with a tenth of a processor and 512 MB, and signs in once.
#   docker build -t gst-deck-demo . && bash tools/check-demo.sh gst-deck-demo
set -euo pipefail
image=$1 port=${PORT:-10000} pass="made-up-$RANDOM-$RANDOM" jar=$(mktemp) page=$(mktemp); at=http://localhost:$port
id=$(docker run -d --network host --cpus 0.1 --memory 512m --memory-swap 512m -e PORT="$port" -e DEMO_PASSWORD="$pass" "$image")
trap 's=$?; [ $s = 0 ] || { echo "FAILED. The demo said:"; docker logs "$id"; }; docker rm -f "$id" >/dev/null; rm -f "$jar" "$page"; exit $s' EXIT
ok() { echo "ok: $1"; }

for _ in $(seq 120); do curl -fs -m 5 "$at/health" >/dev/null && break; sleep 0.5; done
[ "$(curl -fs "$at/health")" = ok ]; ok "answers after $SECONDS s"
[ "$(docker image inspect -f '{{.Config.User}}' "$image")" != "" ]; ok "does not run as root"

curl -fs -c "$jar" -b "$jar" "$at/login" > "$page"; grep -q "Demo with made-up data" "$page"; ok "the sign-in page says that it is a demo"
token=$(sed -n 's/.*name="__RequestVerificationToken"[^>]*value="\([^"]*\)".*/\1/p' "$page" | head -1)
enter() { curl -s -o /dev/null -w '%{http_code}' -c "$jar" -b "$jar" --data-urlencode "__RequestVerificationToken=$token" --data-urlencode "_handler=login" --data-urlencode "Input.Name=staff" --data-urlencode "Input.Password=$1" "$at/login"; }
[ "$(curl -s -o /dev/null -w '%{http_code}' "$at/clients")" = 302 ]; ok "nothing opens without signing in"
[ "$(enter wrong-password-1)" = 200 ]; ok "a wrong password is refused"
[ "$(enter "$pass")" = 302 ]; [ "$(curl -s -o /dev/null -w '%{http_code}' -b "$jar" "$at/clients")" = 200 ]; ok "the chosen password opens it"
curl -fs -b "$jar" -o "$page" "$at/download/export/1"; [ "$(head -c 2 "$page")" = PK ]; ok "makes an Excel workbook of $(wc -c < "$page" | tr -d ' ') bytes"
curl -fs -b "$jar" -o "$page" "$at/download/return/1/Gstr1/2026-09-01"; grep -q '^{"gstin":"[0-9]*ZZZZZ.*"b2b":' "$page"; ok "makes a GSTR-1 file of $(wc -c < "$page" | tr -d ' ') bytes"
curl -s -D- -o /dev/null -H 'X-Forwarded-Proto: https' "$at/login" | grep -qi '^set-cookie:.*; secure'; ok "marks cookies as secure behind https"
echo "uses $(docker stats --no-stream --format '{{.MemUsage}}' "$id")"
