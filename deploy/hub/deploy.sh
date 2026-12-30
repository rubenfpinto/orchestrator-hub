#!/usr/bin/env bash
# Installs or updates the hub on this machine from the files of this folder. Backs up the data before replacing it.
set -euo pipefail
cd "$(dirname "$0")"

keep=5
volume=orchestrator-hub-data
backups="$PWD/backups"

# The running hub is stopped only after the new version is built.
docker compose build --pull
if docker volume inspect "$volume" >/dev/null 2>&1; then
  mkdir -p "$backups" && chmod 700 "$backups"
  docker compose stop
  file="data-$(date +%Y%m%d-%H%M%S).tar.gz"
  # If the backup fails, the previous version starts again and nothing is replaced.
  if ! docker run --rm --user 0 --network none --entrypoint sh -v "$volume:/data:ro" -v "$backups:/backup" orchestrator-hub \
      -c "umask 077 && tar -czf /backup/$file -C /data . && chown $(id -u):$(id -g) /backup/$file"; then
    docker compose start
    echo "The backup failed: the hub was not updated." >&2
    exit 1
  fi
  echo "Backup: $backups/$file"
  ls -1t "$backups"/data-*.tar.gz | tail -n +$((keep + 1)) | xargs -r rm --
fi
docker compose up -d --wait
# Only what was written since this start: the code of an earlier start is no longer valid.
started="$(docker inspect -f '{{.State.StartedAt}}' "$(docker compose ps -q hub)")"
docker compose logs --no-log-prefix --since "$started" hub | grep "Setup code" || echo "The hub is running."
