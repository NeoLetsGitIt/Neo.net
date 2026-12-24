#!/usr/bin/env bash
# 러너를 배정받지 못해 GitHub 이 취소한 실행만 다시 돌린다 (.github/workflows/maui-apple-retry.yml).
#
#   GH_REPO=<owner>/<repo> scripts/rerun-unassigned-runner.sh <run id> [attempt]
#   DRY_RUN=1       판정만 하고 다시 돌리지 않는다 (지난 실행으로 확인할 때)
#   MAX_ATTEMPTS=5  처음 실행을 포함한 최대 시도 횟수
#
# 다시 돌리는 조건 — 하나라도 어긋나면 그대로 둔다:
#   1) 실패한 작업이 모두 "취소됨 · 단계 0개 · 'not acquired by Runner' 주석" 이다
#      (빌드 실패는 단계가 있고, 사람이나 새 푸시가 취소한 실행에는 이 주석이 없다)
#   2) 시도 횟수가 MAX_ATTEMPTS 보다 적다
#   3) 같은 브랜치에 더 새로운 실행이 없다 (옛 커밋을 다시 돌리면 concurrency 가 새 실행을 취소한다)
set -euo pipefail

run_id=${1:?run id 가 필요합니다}
repo=${GH_REPO:?GH_REPO 가 필요합니다}
max=${MAX_ATTEMPTS:-5}
run_api="repos/$repo/actions/runs/$run_id"
attempt=${2:-$(gh api "$run_api" --jq .run_attempt)}

skip() { echo "다시 돌리지 않음: $1"; exit 0; }

jobs=$(gh api --paginate "$run_api/attempts/$attempt/jobs?per_page=100" \
  --jq '.jobs[] | select(.conclusion != "success" and .conclusion != "skipped") | "\(.id) \(.conclusion) \(.steps // [] | length)"')
[ -n "$jobs" ] || skip "실패한 작업이 없습니다"

while read -r id conclusion steps; do
  if [ "$conclusion" != cancelled ] || [ "$steps" != 0 ]; then
    skip "작업 $id 은 러너에서 실행됐습니다 ($conclusion, 단계 $steps개)"
  fi
  unassigned=0
  for try in 1 2 3; do   # 주석이 실행 완료보다 조금 늦게 보일 수 있다
    unassigned=$(gh api "repos/$repo/check-runs/$id/annotations" \
      --jq '[.[] | select(.message | test("not acquired by Runner"))] | length' </dev/null)
    if [ "$unassigned" != 0 ] || [ "$try" = 3 ]; then break; fi
    sleep 5
  done
  [ "$unassigned" != 0 ] || skip "작업 $id 은 러너 미배정이 아닌 이유로 취소됐습니다"
done <<< "$jobs"

if [ "$attempt" -ge "$max" ]; then
  echo "::error::러너를 $attempt번 배정받지 못해 멈춥니다. 나중에 직접 다시 돌리세요: gh run rerun $run_id"
  exit 1
fi

if [ -z "${DRY_RUN:-}" ]; then
  read -r workflow branch < <(gh api "$run_api" --jq '"\(.workflow_id) \(.head_branch)"')
  newest=$(gh api -X GET "repos/$repo/actions/workflows/$workflow/runs" -f branch="$branch" -F per_page=1 --jq '.workflow_runs[0].id')
  [ "$newest" = "$run_id" ] || skip "$branch 에 더 새로운 실행($newest)이 있습니다"
  gh api -X POST "$run_api/rerun" --silent
fi
echo "러너 미배정 — 다시 돌림 (시도 $((attempt + 1))/$max)"
