#!/usr/bin/env bash
# 빌드한 iOS 앱을 시뮬레이터에 설치 · 실행하고 살아 있는지 확인한다 (Mac 전용).
#   scripts/ios-sim-run.sh <시뮬레이터 UDID> <.app 경로> <결과 폴더>
# 통과 조건: 실행 후 25초 동안 종료되지 않고, 다른 앱으로 갔다가 돌아와도 같은 프로세스로 남아 있다.
set -uo pipefail
udid=$1 app=$2 out=$3
mkdir -p "$out"
bundle=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app/Info.plist")
exe=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Info.plist")
started=$(date '+%Y-%m-%d %H:%M:%S')
touch "$out/.started"
echo "앱: $bundle ($exe), 아키텍처: $(lipo -archs "$app/$exe")"

finish() {
  xcrun simctl spawn "$udid" log show --start "$started" --style compact \
    --predicate "process == \"$exe\"" > "$out/device.log" 2>&1 || true
  find "$HOME/Library/Logs/DiagnosticReports" -name "$exe*" -newer "$out/.started" -exec cp {} "$out/" \; 2>/dev/null || true
  if [ "$1" != 0 ]; then
    echo "::group::앱 출력 · 충돌 로그"
    tail -n 60 "$out"/stdout.txt "$out"/stderr.txt 2>/dev/null
    grep -i -E "exception|fatal|scene|assert|crash" "$out/device.log" | tail -n 40
    ls "$out"
    echo "::endgroup::"
  fi
  xcrun simctl terminate "$udid" "$bundle" 2>/dev/null
  exit "$1"
}
fail() { echo "::error::$bundle: $1"; xcrun simctl io "$udid" screenshot "$out/failed.png" 2>/dev/null; finish 1; }

xcrun simctl install "$udid" "$app" || fail "설치 실패"
launch=$(xcrun simctl launch --stdout="$PWD/$out/stdout.txt" --stderr="$PWD/$out/stderr.txt" "$udid" "$bundle") || fail "실행 실패"
pid=${launch##*: }
echo "실행됨: pid $pid"
for i in $(seq 1 25); do
  sleep 1
  kill -0 "$pid" 2>/dev/null || fail "실행 ${i}초 뒤 종료됨"
done
xcrun simctl io "$udid" screenshot "$out/launched.png"

# 장면이 뒤로 갔다가 다시 앞으로 오는 경로
xcrun simctl launch "$udid" com.apple.Preferences >/dev/null || fail "설정 앱 실행 실패"
sleep 4
again=$(xcrun simctl launch "$udid" "$bundle") || fail "다시 앞으로 가져오기 실패"
sleep 4
[ "${again##*: }" = "$pid" ] && kill -0 "$pid" 2>/dev/null || fail "뒤로 갔다 온 뒤 프로세스가 바뀌거나 종료됨"
xcrun simctl io "$udid" screenshot "$out/resumed.png"
echo "통과: 실행 유지, 뒤로 갔다 돌아오기"
finish 0
