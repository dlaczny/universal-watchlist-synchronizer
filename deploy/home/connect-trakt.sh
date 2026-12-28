#!/bin/bash
# Asks for the Trakt Client ID, turns TV shows on, and connects the Trakt account.
# Run it on the Docker host, in the folder with the stack's .env file.
set -euo pipefail
cd "$(dirname "$0")"
umask 077
[[ -f .env ]] || { echo "Brak pliku .env. Najpierw uruchom aplikacje."; exit 1; }

while true; do
  read -rsp "Wklej Client ID z Trakta i nacisnij Enter: " client_id </dev/tty; echo
  client_id="${client_id//[[:space:]]/}"
  [[ "$client_id" =~ ^[A-Za-z0-9_-]{20,128}$ ]] && break
  echo "To nie wyglada na Client ID. Sprobuj jeszcze raz."
done

next=$(mktemp .env.XXXXXX)
trap 'rm -f "$next"' EXIT
{ grep -vE '^(TRAKT_ENABLED|TRAKT_CLIENT_ID)=' .env || true; } > "$next"
printf 'TRAKT_ENABLED=true\nTRAKT_CLIENT_ID=%s\n' "$client_id" >> "$next"
mv "$next" .env
docker compose up --detach --wait --wait-timeout 180

port=$(sed -n 's/^WATCHLIST_API_PORT=//p' .env)
api="http://127.0.0.1:${port:-5000}/api/integrations/trakt"
call() { # method, path; the key goes through stdin, so it never shows in the process list
  sed -n 's/^SYNC_API_KEY=\(.*\)$/header = "X-Watchlist-Sync-Key: \1"/p' .env \
    | curl -s -m 40 -X "$1" -K - "$api$2"
}
field() { sed -n "s/.*\"$1\":\"\([^\"]*\)\".*/\1/p"; }

started=$(call POST /device/start)
code=$(field userCode <<< "$started")
[[ -n "$code" ]] || { echo "Trakt nie podal kodu: $(field error <<< "$started")"; exit 1; }
echo
echo "Otworz $(field verificationUrl <<< "$started") i wpisz kod: $code"
echo "Czekam na potwierdzenie..."
for _ in $(seq 120); do
  sleep 5
  if [[ $(call GET /status | field status) == connected ]]; then
    echo "Gotowe. Seriale wczytaja sie w ciagu kilku minut."
    exit 0
  fi
done
echo "Kod wygasl. Uruchom skrypt jeszcze raz."
exit 1
