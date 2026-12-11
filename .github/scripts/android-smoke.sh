#!/bin/bash
# Installs the APK on the running emulator, starts it, and screenshots the first screen.
# Fails if the app isn't running 40 s later (a crash on start). Used by app-build.yml.
set -u
apk="$1"; shot="$2"; pkg=com.materiasoft.mercurius
log="${shot%.png}-logcat.txt"
adb install -r "$apk" || { echo "::error::adb install failed"; exit 1; }
adb logcat -c
activity=$(adb shell cmd package resolve-activity --brief "$pkg" | tail -1 | tr -d '\r')
echo "::notice title=Android 4a::Launching $activity"
adb shell am start -W -n "$activity"
sleep 40
adb exec-out screencap -p > "$shot"
adb logcat -d > "$log"
# The app's own warnings and errors (AppLoggerProvider writes them to the console = logcat).
grep " mercurius " "$log" | head -8 | while IFS= read -r l; do echo "::warning title=App log::${l:0:2000}"; done
# Anything else that looks like an error from the app's process (WebView console, .NET runtime).
apppid=$(adb shell pidof "$pkg" | tr -d '\r')
if [ -n "$apppid" ]; then
  grep -E " $apppid " "$log" | grep -iE "error|exception|fail|CONSOLE|blazor" | grep -v " mercurius " | head -15 \
    | while IFS= read -r l; do echo "::warning title=App process::${l:0:1500}"; done
fi
grep -ciE " mercurius |DOTNET" "$log" | sed 's/^/::notice title=Android 4b::DOTNET lines in logcat: /'
if adb shell pidof "$pkg" > /dev/null; then
  echo "::notice title=Android 4::The app started on the emulator and was still running after 40 s"
else
  grep -E "FATAL|AndroidRuntime|DOTNET|mono|Exception|$pkg" "$log" | grep -v "^--" | tail -40 | while IFS= read -r l; do echo "::error::${l:0:400}"; done
  echo "::error::The app is not running 40 s after start (crashed?)"
  exit 1
fi
