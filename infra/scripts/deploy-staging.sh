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
: "${AI__Retrieval__Search__Enabled:?AI__Retrieval__Search__Enabled is required}"
: "${AI__Retrieval__Embedding__Enabled:?AI__Retrieval__Embedding__Enabled is required}"
: "${AI__Retrieval__Embedding__ArtifactPath:?AI__Retrieval__Embedding__ArtifactPath is required}"
: "${AI__Retrieval__Indexing__Enabled:?AI__Retrieval__Indexing__Enabled is required}"
: "${AI__Retrieval__Indexing__PublishNotifications:?AI__Retrieval__Indexing__PublishNotifications is required}"
: "${AI__Assistant__Enabled:?AI__Assistant__Enabled is required}"

ENV_FILE="${BANDUP_ENV_FILE:-/home/fpna/bandup/bandup-backend/infra/env/prod.env}"
COMPOSE=(
  docker compose
  --env-file "$ENV_FILE"
  -f infra/docker/docker-compose.prod.yml
  -f infra/docker/docker-compose.staging.yml
)

previous_api="$(docker inspect --format '{{.Config.Image}}' bandup-prod-api-1 2>/dev/null || true)"
previous_worker="$(docker inspect --format '{{.Config.Image}}' bandup-prod-worker-1 2>/dev/null || true)"

deployment_succeeded=false

if [ "$AI__Assistant__Enabled" = "true" ]; then
  : "${AI__Assistant__AvalAI__ApiKey:?AI__Assistant__AvalAI__ApiKey is required when Assistant is enabled}"
fi

MODEL_PATH="${RETRIEVAL_MODEL_PATH:-/srv/bandup/retrieval/current/minilm}"
for artifact in manifest.json model.onnx config.json tokenizer.json tokenizer_config.json special_tokens_map.json vocab.txt; do
  test -r "$MODEL_PATH/$artifact" || { echo "Missing retrieval artifact: $MODEL_PATH/$artifact" >&2; exit 1; }
done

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
    test "$AI__Retrieval__Indexing__Enabled" = "true"
    test "$AI__Retrieval__Embedding__Enabled" = "true"
    test -r "$AI__Retrieval__Embedding__ArtifactPath/manifest.json"
    test "$AI__Retrieval__Reranking__Enabled" = "false"
'
"${COMPOSE[@]}" run --rm --no-deps -T --entrypoint sh api -ec '
    test "$Captcha__Provider" = "Turnstile"
    test -n "$Captcha__SiteKey"
    test -n "$Captcha__SecretKey"
    test "$CreditPurchases__Enabled" = "true"
    test "$AI__Retrieval__Search__Enabled" = "true"
    test "$AI__Retrieval__Embedding__Enabled" = "true"
    test "$AI__Retrieval__Indexing__PublishNotifications" = "true"
    test -r "$AI__Retrieval__Embedding__ArtifactPath/manifest.json"
    test "$AI__Retrieval__Reranking__Enabled" = "false"
    test "$AI__Assistant__AvalAI__Model" = "gpt-4.1-mini"
    if [ "$AI__Assistant__Enabled" = "true" ]; then test -n "$AI__Assistant__AvalAI__ApiKey"; fi
'

rollback() {
  if [ -n "$previous_api" ] && [ -n "$previous_worker" ]; then
    echo "Deployment failed; restoring previous images."
    API_IMAGE="$previous_api" WORKER_IMAGE="$previous_worker" "${COMPOSE[@]}" up -d --no-deps api worker
  else
    echo "Deployment failed; no previous API and Worker images were found, so rollback is unavailable." >&2
  fi
}

# An explicit `exit 1` does not fire Bash's ERR trap. Use EXIT so health-check
# timeouts and every other failed deployment path restore the previous release.
on_exit() {
  local status=$?
  trap - EXIT

  if [ "$deployment_succeeded" != "true" ]; then
    rollback || status=1
  fi

  exit "$status"
}
trap on_exit EXIT

"${COMPOSE[@]}" pull api worker
"${COMPOSE[@]}" run --rm api --migrate
"${COMPOSE[@]}" up -d --no-deps api worker

for _ in $(seq 1 30); do
  if curl --fail --silent http://127.0.0.1:8000/ready >/dev/null \
      && [ "$(docker inspect --format '{{.State.Status}}' bandup-prod-worker-1 2>/dev/null || true)" = "running" ]; then
    deployment_succeeded=true
    docker image prune -f
    "${COMPOSE[@]}" ps
    exit 0
  fi
  sleep 3
done

echo "API readiness or Worker startup timed out." >&2
docker logs --tail 100 bandup-prod-api-1 || true
exit 1
