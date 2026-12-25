#!/usr/bin/env bash
# 전용 앱(samples/Board/godot)을 에뮬레이터 · 폰에 깔아, 웹 사람과 두 게임을 끝까지 둔다 (앱 쪽 진행은 godot/Scenario.cs).
# 저장소 루트에서: bash samples/Board/smoke/godot-android.sh — 서버가 5230 에 떠 있고 APK 가 godot/out 에 있어야 한다
set -u
app=com.neoletsgitit.neoboardlive
files=/sdcard/Android/data/$app/files
shots=samples/Board/godot/shots
name=app$RANDOM
mkdir -p $shots

adb install -r samples/Board/godot/out/neo-board-live.apk || exit 1
node samples/Board/smoke/web-player.mjs $name > $shots/web.log 2>&1 &
web=$!
adb logcat -c
activity=$(adb shell cmd package resolve-activity --brief $app | tail -1 | tr -d '\r')
adb shell am start -W -n "$activity" --esa command_line_params \
  "--,--auto=plane-spin+fruit-bell,--enter=10.0.2.2:5230,--name=$name,--https=https://github.com"

code=1
for _ in $(seq 100); do
  sleep 5
  adb logcat -d > $shots/logcat.txt
  if grep -q '\[DONE\]' $shots/logcat.txt; then code=0; break; fi
  if grep -q '\[FAIL\]\|FATAL EXCEPTION' $shots/logcat.txt; then break; fi
done
adb exec-out screencap -p > $shots/last.png
adb pull $files/shots $shots/app > /dev/null
adb shell cat $files/config.json
kill $web
grep -i 'godot' $shots/logcat.txt | grep -v ' D ' | tail -60
cat $shots/web.log
exit $code
