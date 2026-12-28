#!/usr/bin/env bash
# 전용 앱(samples/Board/godot)을 에뮬레이터 · 폰에 깔아, 웹 사람과 모든 게임을 해 본다: 실시간 게임은 끝까지, 나머지는 1분씩 (앱 쪽 진행은 godot/Scenario.cs).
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
# 네 명부터 하는 게임의 빈자리
node samples/Board/smoke/guests.mjs $name 2 wild-shootout > $shots/guests.log 2>&1 &
guests=$!
adb logcat -c
adb shell settings put global hide_error_dialogs 1 # 느린 에뮬레이터의 다른 앱이 띄우는 창
activity=$(adb shell cmd package resolve-activity --brief $app | tail -1 | tr -d '\r')
# 한 번 켜서 설정 폴더를 만들게 한 뒤, 할 일을 args.txt 로 주고 다시 켠다
adb shell am start -W -n "$activity"
for _ in $(seq 30); do adb shell ls $files/config.json > /dev/null 2>&1 && break; sleep 2; done
sleep 3
adb exec-out screencap -p > $shots/first.png
adb shell am force-stop $app
printf '%s\n' --auto=plane-spin+fruit-bell+bug-chase+dice-casino+color-cards+secret-code+tile-rummy+gem-merchant+castle-roads+wild-shootout+chess+janggi+go+sudoku+parking-escape+world-estate+island-village+corner-blocks+pinball-draw+ladder-draw --solo --limit=60 --shots=3 --enter=10.0.2.2:5230 --name=$name --https=https://github.com > $shots/args.txt
adb push $shots/args.txt $files/args.txt
adb shell am start -W -n "$activity"

code=1
for _ in $(seq 420); do
  sleep 5
  adb logcat -d > $shots/logcat.txt
  if grep -q '\[DONE\]' $shots/logcat.txt; then code=0; break; fi
  if grep -q '\[FAIL\]\|FATAL EXCEPTION' $shots/logcat.txt; then break; fi
done
adb exec-out screencap -p > $shots/last.png
adb pull $files/shots $shots/app > /dev/null
adb shell cat $files/config.json
kill $web $guests
grep -i 'godot' $shots/logcat.txt | grep -v ' D ' | tail -80
cat $shots/web.log $shots/guests.log
exit $code
