#!/bin/bash
# Asks for the optional Radarr and MDBList keys, checks them, and adds them to .env.
# Other lines of .env stay as they are. Enter alone skips a key.
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")"
umask 077
[[ -f .env ]] || { echo "Brak pliku .env. Najpierw ustaw podstawowe klucze."; exit 1; }
radarr_url="${1:-$(sed -n 's/^RADARR_URL=//p' .env | tail -1)}"

ask() { # prompt, pattern
  local value
  while true; do
    read -rsp "$1: " value </dev/tty; echo >&2
    value="${value//[[:space:]]/}"
    [[ -z "$value" || "$value" =~ $2 ]] && { printf '%s' "$value"; return; }
    echo "To nie wyglada na ten klucz. Sprobuj jeszcze raz." >&2
  done
}
check() { # curl config on stdin, so the key never shows in the process list
  curl -s -m 20 -o /dev/null -w '%{http_code}' -K - || true
}
save() { # name, value
  local rest
  rest=$(grep -v "^$1=" .env || true)
  printf '%s\n%s=%s\n' "$rest" "$1" "$2" > .env.new
  mv .env.new .env
}

if [[ -n "$radarr_url" ]]; then
  radarr=$(ask "Wklej klucz API Radarra i nacisnij Enter (sam Enter pomija)" '^[a-f0-9]{32}$')
  if [[ -n "$radarr" ]]; then
    code=$(printf 'url = "%s/api/v3/system/status"\nheader = "X-Api-Key: %s"\n' "${radarr_url%/}" "$radarr" | check)
    [[ "$code" == 200 ]] || { echo "Radarr odrzucil klucz (odpowiedz $code). Nic nie zapisano."; exit 1; }
    save RADARR_URL "${radarr_url%/}"
    save RADARR_API_KEY "$radarr"
    echo "Radarr: OK"
  fi
else
  echo "Radarr pominiety: podaj jego adres jako argument skryptu."
fi

mdblist=$(ask "Wklej klucz API MDBList i nacisnij Enter (sam Enter pomija)" '^[A-Za-z0-9]{20,64}$')
if [[ -n "$mdblist" ]]; then
  code=$(printf 'url = "https://api.mdblist.com/user?apikey=%s"\n' "$mdblist" | check)
  [[ "$code" == 200 ]] || { echo "MDBList odrzucil klucz (odpowiedz $code). Klucza MDBList nie zapisano."; mdblist=""; }
fi
if [[ -n "$mdblist" ]]; then
  save MDBLIST_API_KEY "$mdblist"
  echo "MDBList: OK"
fi

docker compose up --detach --wait --wait-timeout 180
echo "Gotowe."
