#!/usr/bin/env bash
# Replaces the data of the hub with a backup made by deploy.sh.
set -euo pipefail
# The file is relative to the folder where the command was typed.
file="$(realpath -q -- "${1:-}" || true)"
cd "$(dirname "$0")"

volume=orchestrator-hub-data
if [ ! -f "$file" ]; then
  echo "Usage: ./restore.sh <backup file>. Backups:" >&2
  ls -1t backups/data-*.tar.gz >&2 2>/dev/null || true
  exit 2
fi
folder="$(cd "$(dirname "$file")" && pwd)"
name="$(basename "$file")"

run() { docker run --rm --user 0 --network none --entrypoint sh -v "$volume:/data" -v "$folder:/backup:ro" orchestrator-hub -c "$1"; }

# Check the file before touching the current data.
run "tar -tzf '/backup/$name' ./hub.db >/dev/null"
docker compose stop
run "find /data -mindepth 1 -delete && tar -xzf '/backup/$name' -C /data"
docker compose up -d --wait
echo "Restored: $name"
