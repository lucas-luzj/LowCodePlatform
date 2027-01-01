#!/usr/bin/env bash
set -euo pipefail

# CI databases are disposable and are used to test application/schema behavior,
# not PostgreSQL crash recovery or durable-commit guarantees. Relax durability
# settings only inside this short-lived service container to reduce integration
# test latency. Production and developer databases are never touched.
mapfile -t containers < <(docker ps --filter 'ancestor=postgres:18' --format '{{.ID}}')
if [[ "${#containers[@]}" -ne 1 ]]; then
  echo "::error::Expected exactly one postgres:18 service container; found ${#containers[@]}."
  exit 1
fi
container_id="${containers[0]}"

for setting in fsync synchronous_commit full_page_writes autovacuum; do
  docker exec "$container_id" psql -U postgres -d postgres -v ON_ERROR_STOP=1 \
    -c "ALTER SYSTEM SET $setting = off"
done
docker exec "$container_id" psql -U postgres -d postgres -v ON_ERROR_STOP=1 \
  -c "SELECT pg_reload_conf();"

actual="$(docker exec "$container_id" psql -U postgres -d postgres -Atc \
  "SELECT name || '=' || setting FROM pg_settings WHERE name IN ('autovacuum', 'fsync', 'full_page_writes', 'synchronous_commit') ORDER BY name")"
expected="$(printf 'autovacuum=off\nfsync=off\nfull_page_writes=off\nsynchronous_commit=off')"
printf 'Disposable PostgreSQL test settings:\n%s\n' "$actual"
if [[ "$actual" != "$expected" ]]; then
  echo "::error::PostgreSQL test tuning did not take effect."
  exit 1
fi
