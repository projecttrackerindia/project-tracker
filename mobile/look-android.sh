#!/usr/bin/env bash
# Opens the app on the connected (simulated) phone: the sign-in page, then without internet, then again; then three notifications and a press on one. Screenshots go to shots/.
set -euo pipefail
cd "$(dirname "$0")"; mkdir -p shots
APP=in.projecttracker.app
open() { adb shell am start -W -n $APP/.MainActivity >/dev/null; sleep "$1"; }
shot() { adb exec-out screencap -p > "shots/$1.png"; }
adb install -r ProjectTracker.apk
open 30; shot 1-open
adb shell pidof $APP
adb shell am force-stop $APP; adb shell cmd connectivity airplane-mode enable; sleep 3
open 12; shot 2-offline
adb shell cmd connectivity airplane-mode disable; sleep 30; shot 3-back-online
adb shell pidof $APP
adb logcat -d -t 2000 | grep -iE "capacitor|AndroidRuntime" | tail -40 > shots/log.txt || true
# Notifications, made by the app's own code (native/device), without Google.
(cd android && ./gradlew --no-daemon -q :app:assembleDebug :app:assembleDebugAndroidTest)
adb uninstall $APP >/dev/null; adb install android/app/build/outputs/apk/debug/app-debug.apk; adb install android/app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell pm grant $APP android.permission.POST_NOTIFICATIONS
adb shell am instrument -w -e class $APP.AlertsOnPhoneTest $APP.test/androidx.test.runner.AndroidJUnitRunner | tee shots/device-test.txt; grep -q '^OK' shots/device-test.txt
adb shell cmd statusbar expand-notifications; sleep 4; shot 4-notifications
