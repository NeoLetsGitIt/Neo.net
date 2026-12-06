#!/usr/bin/env bash
# 운영 서버에서 실행: 새 이미지로 교체하고, 헬스 체크가 실패하면 직전 버전으로 되돌린다.
#   REGISTRY=ghcr.io/<owner> IMAGE_TAG=sha-<commit> ./deploy.sh
set -euo pipefail

: "${REGISTRY:?REGISTRY 가 필요합니다 (예: ghcr.io/owner)}"
: "${IMAGE_TAG:?IMAGE_TAG 가 필요합니다 (예: sha-1a2b3c...)}"

cd "$(dirname "$0")"
for f in .env.production heroes.env sample.env; do
  [ -f "$f" ] || { echo "$f 이 없습니다 ($f.example 참고)"; exit 1; }
done

COMPOSE=(docker compose -f docker-compose.prod.yml)
PREVIOUS_TAG="$(cat .deployed-tag 2>/dev/null || true)"
export REGISTRY

up() {
  IMAGE_TAG="$1" "${COMPOSE[@]}" up -d --remove-orphans --wait --wait-timeout 300
}

echo "▶ 이미지 받기: $IMAGE_TAG"
IMAGE_TAG="$IMAGE_TAG" "${COMPOSE[@]}" pull --quiet

echo "▶ 교체 (마이그레이션은 앱 시작 시 적용)"
if up "$IMAGE_TAG"; then
  echo "$IMAGE_TAG" > .deployed-tag
  echo "$(date -u +%FT%TZ) $IMAGE_TAG" >> .deploy-history
  docker image prune -f > /dev/null
  echo "✅ 배포 완료: $IMAGE_TAG"
  exit 0
fi

echo "❌ 헬스 체크 실패: $IMAGE_TAG"
IMAGE_TAG="$IMAGE_TAG" "${COMPOSE[@]}" logs --no-color --tail 200 heroes-web sample-web || true

if [ -n "$PREVIOUS_TAG" ]; then
  echo "↩ 직전 버전으로 되돌림: $PREVIOUS_TAG"
  # 주의: 새 버전이 이미 적용한 DB 마이그레이션은 되돌리지 않는다 (마이그레이션은 하위 호환으로 작성할 것).
  up "$PREVIOUS_TAG" || echo "⚠ 되돌리기도 실패했습니다. 수동 확인이 필요합니다."
fi
exit 1
