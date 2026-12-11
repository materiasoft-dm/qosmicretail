#!/bin/bash
# Installs the APK on the running emulator, starts it, and screenshots the first screen.
# Fails if the app isn't running 45 s later (a crash on start). Used by app-build.yml.
set -u
apk="$1"; shot="$2"; pkg=com.materiasoft.mercurius
adb install -r "$apk" || { echo "::error::adb install failed"; exit 1; }
adb shell monkey -p "$pkg" -c android.intent.category.LAUNCHER 1 > /dev/null
sleep 45
adb exec-out screencap -p > "$shot"
if adb shell pidof "$pkg" > /dev/null; then
  echo "::notice title=Android 4::The app started on the emulator and was still running after 45 s"
else
  adb logcat -d -s AndroidRuntime:E DOTNET:E mono-rt:E | tail -40 | while IFS= read -r l; do echo "::error::${l}"; done
  echo "::error::The app is not running 45 s after start (crashed?)"
  exit 1
fi
