#!/usr/bin/env bash
set -u
cd "$(dirname "$0")/../.."
OUT="tests/e2e/out"
mkdir -p "$OUT"
SUMMARY="$OUT/SUMMARY.md"

DOTNET12=""
DOTNET10=""
[ -x "$HOME/.dotnet10/dotnet" ] && DOTNET12="--dotnet $HOME/.dotnet10/dotnet"
[ -x "$HOME/.dotnet9/dotnet" ] && DOTNET10="--dotnet $HOME/.dotnet9/dotnet"

{
  echo "# Protonfin test summary"
  echo
  echo "Date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  echo "Commit: $(git rev-parse --short HEAD)"
  echo
} > "$SUMMARY"

run_one() {
  label="$1"
  shift
  echo "Running $label (this can take several minutes)..."
  python3 tests/e2e/run.py --label "$label" "$@" > "$OUT/console-$label.txt" 2>&1
  code=$?
  {
    echo "## $label (exit code $code)"
    echo
    if [ -f "$OUT/report-$label.md" ]; then
      cat "$OUT/report-$label.md"
    else
      echo "No report was written. Last console lines:"
      echo
      echo '```'
      tail -n 25 "$OUT/console-$label.txt"
      echo '```'
    fi
    echo
  } >> "$SUMMARY"
}

run_one build-12 --abi 12 $DOTNET12
run_one build-10.11 --abi 10.11 $DOTNET10
run_one release-12 --abi 12 --source release --skip-stream
run_one release-10.11 --abi 10.11 --source release --skip-stream

{
  echo "## Leftovers (all three lists should be empty)"
  echo
  echo '```'
  docker ps -a --filter label=protonfin-e2e --format '{{.Names}}'
  docker images --filter label=protonfin-e2e --format '{{.Repository}}:{{.Tag}}'
  docker network ls --filter label=protonfin-e2e --format '{{.Name}}'
  echo '```'
} >> "$SUMMARY"

sed -i -E 's#https?://[^ )]+#[url]#g' "$SUMMARY"
cat "$SUMMARY"
echo
echo "FINISHED. The summary above is saved in $SUMMARY"
