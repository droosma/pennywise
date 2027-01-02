#!/usr/bin/env bash
# Takes a picture of every page with the made-up demo household, at 1920, 1280 and 390 pixels, dark and light.
#   scripts/look.sh [folder for the pictures, default look/]
# It starts its own app on a free port with a new temporary data folder, and stops only that process.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
out=$(realpath -m "${1:-look}")
base=${TMPDIR:-/tmp}
[ ${#base} -le 26 ] || base=/tmp
work=$(mktemp -d "${base%/}/pennywise-run-$(id -u)-$$-XXXXXX")
app=
shoot=
stop() {
  [ -z "$1" ] || { kill "$1" 2>/dev/null && wait "$1" 2>/dev/null; } || true
}
cleanup() {
  stop "$shoot"
  stop "$app"
  rm -rf "$work" 2>/dev/null || { sleep 1; rm -rf "$work"; }
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

dotnet build tools/Pennywise.Demo -v quiet -nologo >"$work/build.log" || { cat "$work/build.log"; exit 1; }
dotnet build src/Pennywise.Host -v quiet -nologo >"$work/build.log" || { cat "$work/build.log"; exit 1; }
demo=$PWD/tools/Pennywise.Demo/bin/Debug/net10.0/Pennywise.Demo.dll
TMPDIR=$base dotnet "$demo" tidy
export TMPDIR=$work
DOTNET_ENVIRONMENT=Development dotnet "$demo" fill "$work/data"

(
  cd src/Pennywise.Host
  exec env ASPNETCORE_ENVIRONMENT=Development Data__Folder="$work/data" Excel__Folder="$work/data" \
    Auth__FakeLogin__Enabled=true Model__Url=http://127.0.0.1:9 Model__Name=demo-model Model__Key= \
    dotnet bin/Debug/net10.0/Pennywise.Host.dll --urls http://127.0.0.1:0
) >"$work/app.log" 2>&1 &
app=$!

address=
for _ in $(seq 100); do
  address=$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9]*\).*/\1/p' "$work/app.log" | head -1)
  [ -z "$address" ] || break
  kill -0 "$app" 2>/dev/null || break
  sleep 0.2
done
[ -n "$address" ] || { echo "Pennywise did not start:"; cat "$work/app.log"; exit 1; }

mkdir -p "$out"
rm -f "$out"/*-{1920,1280,390}-{dark,light}.png
dotnet "$demo" shoot "$work/data" "$address" "$out" &
shoot=$!
wait "$shoot"
shoot=
echo "The pictures are in $out"
