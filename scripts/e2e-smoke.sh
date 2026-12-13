#!/usr/bin/env bash
# docker compose 로 띄운 전체 스택을 HTTP 로 점검한다 (CI e2e 작업, 로컬 수동 점검 공용).
#   docker compose up -d --build --wait && ./scripts/e2e-smoke.sh
set -euo pipefail

HEROES="${HEROES_URL:-http://localhost:8081}"
SAMPLE="${SAMPLE_URL:-http://localhost:8082}"
MAILPIT="${MAILPIT_URL:-http://localhost:8025}"
RABBIT="${RABBITMQ_API:-http://localhost:15672}"
set -a; [ -f .env ] && . ./.env || . ./.env.example; set +a

step() { echo; echo "▶ $*"; }
json() { curl -fsS -H 'Content-Type: application/json' "$@"; }
# 응답 본문에 문자열이 있는지. "curl | grep -q" 는 pipefail 에서 쓰지 않는다 — grep -q 가 먼저 끝나 파이프를 닫으면
# curl 이 "Failed writing body"(23)로 실패해 결과가 타이밍에 달린다. 본문을 다 받은 뒤 검사한다.
contains() { local body; body=$(curl -fsS "$1"); grep -qF -- "$2" <<< "$body"; }

step "Heroes: 헬스 체크 / 마이그레이션 + 시드 데이터"
contains "$HEROES/health" Healthy
curl -fsS "$HEROES/api/heroes" | jq -e '.items | map(.heroName) | index("Spider-Man") != null' > /dev/null
contains "$HEROES/heroes" "Spider-Man"   # Blazor 사전 렌더링

step "Heroes: 회원 가입 → 인증 메일(Mailpit) → 토큰 → 히어로 등록"
EMAIL="e2e-$(date +%s)-$RANDOM@neo.test"
json -X POST "$HEROES/api/account/register" -d "{\"email\":\"$EMAIL\",\"password\":\"Passw0rd!\",\"displayName\":\"E2E\"}" > /dev/null
for i in $(seq 1 20); do
  TOTAL=$(curl -fsS "$MAILPIT/api/v1/search?query=to:$EMAIL" | jq '.total')
  [ "$TOTAL" -ge 1 ] && break; sleep 0.5
done
[ "$TOTAL" -ge 1 ] || { echo "인증 메일이 도착하지 않았습니다"; exit 1; }

TOKEN=$(json -X POST "$HEROES/api/account/token" -d "{\"email\":\"$EMAIL\",\"password\":\"Passw0rd!\"}" | jq -r '.accessToken')
HERO="E2E-$RANDOM"
json -X POST "$HEROES/api/heroes" -H "Authorization: Bearer $TOKEN" -d "{\"heroName\":\"$HERO\",\"firstName\":\"길동\",\"lastName\":\"홍\",\"comicId\":1}" \
  | jq -e --arg h "$HERO" '.heroName == $h and .comicName == "Marvel"' > /dev/null

step "Heroes: React 화면(/app) — 깊은 주소도 index.html 로"
contains "$HEROES/app/heroes/1" "id=\"root\""

step "Heroes: 인증 없는 쓰기는 401"
CODE=$(curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' -X POST "$HEROES/api/heroes" -d '{"heroName":"x","comicId":1}')
[ "$CODE" = "401" ] || { echo "기대 401, 실제 $CODE"; exit 1; }

step "Heroes: RabbitMQ 소비 큐가 바인딩되어 있다"
# 관리 API 의 consumers 수는 통계 주기(기본 5초)마다 갱신된다 — 소비자가 막 붙었으면 잠시 0 으로 보인다
CONSUMERS=0
for i in $(seq 1 30); do
  CONSUMERS=$(curl -fsS -u "$RABBITMQ_USER:$RABBITMQ_PASSWORD" "$RABBIT/api/queues/%2F/heroes" | jq '.consumers // 0')
  [ "$CONSUMERS" -ge 1 ] && break; sleep 1
done
[ "$CONSUMERS" -ge 1 ] || { echo "heroes 큐에 소비자가 없습니다"; exit 1; }

step "Sample(MariaDB): 헬스 체크 / 시드 / 등록"
contains "$SAMPLE/health" Healthy
curl -fsS "$SAMPLE/api/products" | jq -e '.totalCount >= 3' > /dev/null
json -X POST "$SAMPLE/api/products" -d "{\"name\":\"E2E 상품 $RANDOM\",\"price\":1000,\"stock\":1}" | jq -e '.price == 1000' > /dev/null

echo; echo "✅ e2e 점검 통과"
