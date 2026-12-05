#!/usr/bin/env bash

set -euo pipefail

cd "$(dirname "$0")/../.."

: "${API_IMAGE:?API_IMAGE is required}"
: "${WORKER_IMAGE:?WORKER_IMAGE is required}"
: "${Features__WritingSubmissionEnabled:?Features__WritingSubmissionEnabled is required}"
: "${AI__AvalAI__BaseUrl:?AI__AvalAI__BaseUrl is required}"
: "${AI__AvalAI__Model:?AI__AvalAI__Model is required}"
: "${AI__AvalAI__MaxOutputTokens:?AI__AvalAI__MaxOutputTokens is required}"
: "${AI__AvalAI__ApiKey:?AI__AvalAI__ApiKey is required}"
: "${Writing__Processing__RequestTimeout:?Writing__Processing__RequestTimeout is required}"
: "${Writing__Processing__LeaseDuration:?Writing__Processing__LeaseDuration is required}"
: "${Writing__Processing__TotalDeadline:?Writing__Processing__TotalDeadline is required}"
: "${Writing__Processing__MaxAttempts:?Writing__Processing__MaxAttempts is required}"
: "${CAPTCHA_PROVIDER:?CAPTCHA_PROVIDER is required}"
: "${CAPTCHA_SITE_KEY:?CAPTCHA_SITE_KEY is required}"
: "${CAPTCHA_SECRET_KEY:?CAPTCHA_SECRET_KEY is required}"
: "${CreditPurchases__Enabled:?CreditPurchases__Enabled is required}"
: "${CreditPurchases__AllowMockInProduction:?CreditPurchases__AllowMockInProduction is required}"

ENV_FILE="${BANDUP_ENV_FILE:-/home/fpna/bandup/bandup-backend/infra/env/prod.env}"
COMPOSE=(
  docker compose
  --env-file "$ENV_FILE"
  -f infra/docker/docker-compose.prod.yml
  -f infra/docker/docker-compose.staging.yml
)

previous_api="$(docker inspect --format '{{.Config.Image}}' bandup-prod-api-1 2>/dev/null || true)"
previous_worker="$(docker inspect --format '{{.Config.Image}}' bandup-prod-worker-1 2>/dev/null || true)"

"${COMPOSE[@]}" config --quiet
"${COMPOSE[@]}" run --rm --no-deps -T --entrypoint sh worker -ec '
    test "$Features__WritingSubmissionEnabled" = "true"
    test -n "$AI__AvalAI__BaseUrl"
    test -n "$AI__AvalAI__Model"
    test -n "$AI__AvalAI__ApiKey"
    test "$AI__AvalAI__MaxOutputTokens" = "4000"
    test "$Writing__Processing__RequestTimeout" = "00:04:00"
    test "$Writing__Processing__LeaseDuration" = "00:04:10"
    test "$Writing__Processing__TotalDeadline" = "00:05:00"
    test "$Writing__Processing__MaxAttempts" = "1"
'
"${COMPOSE[@]}" run --rm --no-deps -T --entrypoint sh api -ec '
    test "$Captcha__Provider" = "Turnstile"
    test -n "$Captcha__SiteKey"
    test -n "$Captcha__SecretKey"
    test "$CreditPurchases__Enabled" = "true"
    test "$CreditPurchases__AllowMockInProduction" = "true"
'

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