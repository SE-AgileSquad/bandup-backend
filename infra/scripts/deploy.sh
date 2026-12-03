#!/usr/bin/env bash
# Pulls the latest images and (re)starts the production stack. Runs migrations explicitly
# before swapping traffic over, per ADR 0007 (migrations are never automatic on startup).
#
# Run from the repository root on the server, with infra/env/prod.env already in place.
# CI calls this over SSH after a successful build; it can also be run by hand.

set -euo pipefail

cd "$(dirname "$0")/../.."

COMPOSE="docker compose --env-file infra/env/prod.env -f infra/docker/docker-compose.prod.yml"

echo "== Pulling images =="
$COMPOSE pull api worker

echo "== Checking Writing admission configuration =="
$COMPOSE run --rm --no-deps -T --entrypoint sh worker -ec '
    if printf "%s\n" "$Features__WritingSubmissionEnabled" | grep -iq "^[[:space:]]*true[[:space:]]*$"; then
        case "$AI__AvalAI__ApiKey" in
            *[![:space:]]*) ;;
            *) echo "AI__AvalAI__ApiKey is required to enable Writing admission." >&2; exit 1 ;;
        esac
    fi'

echo "== Waiting for PostgreSQL =="
$COMPOSE up -d --wait --wait-timeout 180 db

echo "== Applying database migrations =="
$COMPOSE run --rm --no-deps api --migrate

echo "== Starting Worker recovery =="
$COMPOSE up -d --wait --wait-timeout 180 worker

echo "== Waiting for Redis and RabbitMQ before API rollout =="
$COMPOSE up -d --wait --wait-timeout 180 redis rabbitmq

echo "== Rolling out api, worker and nginx =="
$COMPOSE up -d --wait --wait-timeout 180 api worker nginx certbot
$COMPOSE exec -T api curl --fail --silent --show-error --output /dev/null http://localhost:8080/ready

echo "== Pruning old images =="
docker image prune -f

echo "== Current status =="
$COMPOSE ps
