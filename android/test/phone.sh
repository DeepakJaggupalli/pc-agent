#!/bin/bash
# Starts an emulated phone and waits until it can be used: phone.sh <Android API level> <default or google_apis>
image="system-images;android-$1;$2;x86_64"; tools="$ANDROID_HOME/cmdline-tools/latest/bin"
export PATH="$ANDROID_HOME/platform-tools:$PATH"
mkdir -p "$ANDROID_AVD_HOME"
for i in 1 2 3; do yes 2>/dev/null | "$tools/sdkmanager" --install emulator platform-tools "$image" > /dev/null && break; sleep 10; done
echo no | "$tools/avdmanager" create avd --force -n phone -k "$image" -d pixel_5 > /dev/null || exit 1

# The old ones do not start with more memory than this.
if [ "${1%%.*}" -lt 26 ]; then size="-cores 2 -memory 2048"; else size="-cores 4 -memory 4096"; fi
for try in 1 2 3; do
  SECONDS=0
  nohup "$ANDROID_HOME/emulator/emulator" -avd phone -no-window -gpu swiftshader_indirect -no-snapshot -noaudio -no-boot-anim -camera-back none -camera-front none $size > emulator.txt 2>&1 &
  while [ $SECONDS -lt 200 ]; do
    # Old versions sometimes never answer the first question, so do not wait for long.
    if [ "$(timeout 8 adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1 ]; then echo "The phone started after $SECONDS s"; exit 0; fi
    sleep 2
  done
  echo "The phone did not start, trying again"; tail -5 emulator.txt
  pkill -9 -f qemu-system; timeout 10 adb kill-server; sleep 3
done
exit 1
