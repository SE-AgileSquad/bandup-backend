#!/usr/bin/env bash

set -euo pipefail

cd "$(dirname "$0")/../.."

: "${API_IMAGE:?API_IMAGE is required}"
: "${WORKER_IMAGE:?WORKER_IMAGE is required}"

ENV_FILE="${BANDUP_ENV_FILE:-/home/fpna/bandup/bandup-backend/infra/env/prod.env}"
COMPOSE=(
  docker compose
  --env-file "$ENV_FILE"
  -f infra/docker/docker-compose.prod.yml
  -f infra/docker/docker-compose.staging.yml
)

previous_api="$(docker inspect --format '{{.Config.Image}}' bandup-prod-api-1 2>/dev/null || true)"
previous_worker="$(docker inspect --format '{{.Config.Image}}' bandup-prod-worker-1 2>/dev/null || true)"

rollback() {
  if [ -n "$previous_api" ] && [ -n "$previous_worker" ]; then
    echo "Deployment failed; restoring previous images."
    API_IMAGE="$previous_api" WORKER_IMAGE="$previous_worker" "${COMPOSE[@]}" up -d --no-deps api worker
  fi
}
trap rollback ERR

"${COMPOSE[@]}" pull api worker
"${COMPOSE[@]}" run --rm api --migrate
"${COMPOSE[@]}" up -d --no-deps api worker

for _ in $(seq 1 30); do
  if curl --fail --silent http://127.0.0.1:8000/health >/dev/null; then
    trap - ERR
    docker image prune -f
    "${COMPOSE[@]}" ps
    exit 0
  fi
  sleep 3
done

docker logs --tail 100 bandup-prod-api-1 || true
exit 1
