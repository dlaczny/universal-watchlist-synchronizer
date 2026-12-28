#!/bin/bash
# Asks for the Sonarr key, checks it, and adds it to .env. Other lines of .env stay as they are.
# Usage: add-sonarr-key.sh <Sonarr address>
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")"
umask 077
[[ -f .env ]] || { echo "Brak pliku .env. Najpierw ustaw podstawowe klucze."; exit 1; }
url="${1:-$(sed -n 's/^SONARR_URL=//p' .env | tail -1)}"
url="${url%/}"
[[ -n "$url" ]] || { echo "Podaj adres Sonarra jako argument skryptu."; exit 1; }

read -rsp "Wklej klucz API Sonarra i nacisnij Enter: " key </dev/tty; echo
key="${key//[[:space:]]/}"
[[ "$key" =~ ^[a-f0-9]{32}$ ]] || { echo "To nie wyglada na klucz Sonarra. Nic nie zapisano."; exit 1; }
# The key goes through stdin, so it never shows in the process list.
code=$(printf 'url = "%s/api/v3/system/status"\nheader = "X-Api-Key: %s"\n' "$url" "$key" \
  | curl -s -m 20 -o /dev/null -w '%{http_code}' -K - || true)
[[ "$code" == 200 ]] || { echo "Sonarr odrzucil klucz (odpowiedz $code). Nic nie zapisano."; exit 1; }

rest=$(grep -vE '^SONARR_(URL|API_KEY)=' .env || true)
printf '%s\nSONARR_URL=%s\nSONARR_API_KEY=%s\n' "$rest" "$url" "$key" > .env.new
mv .env.new .env
docker compose up --detach --wait --wait-timeout 180
echo "Sonarr: OK. Gotowe."
