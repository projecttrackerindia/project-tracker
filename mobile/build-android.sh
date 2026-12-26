#!/usr/bin/env bash
# Builds the Android app: ProjectTracker.apk (to install and test) and ProjectTracker.aab (what Google Play takes).
# Needs Node 22+, JDK 21, ImageMagick and the Android SDK 36 (ANDROID_HOME).
# With ANDROID_KEYSTORE, ANDROID_KEYSTORE_PASSWORD and ANDROID_KEY_ALIAS it is signed for the store; without them with a test key.
set -euo pipefail
cd "$(dirname "$0")"
npm ci --no-audit --no-fund
rm -rf android; npx cap add android; npx cap sync android
python3 patch.py android
RES=android/app/src/main/res
for s in mdpi:48 hdpi:72 xhdpi:96 xxhdpi:144 xxxhdpi:192; do d="$RES/mipmap-${s%%:*}"; n="${s##*:}"
  convert icons/icon-round-corners.png -resize "${n}x$n" "$d/ic_launcher.png"; cp "$d/ic_launcher.png" "$d/ic_launcher_round.png"
  for l in foreground background; do convert "icons/$l.png" -resize "$((n * 9 / 4))x$((n * 9 / 4))" "$d/ic_launcher_$l.png"; done
done
find $RES -name splash.png | while read -r f; do convert icons/splash.png -resize "$(identify -format '%wx%h^' "$f")" -gravity center -extent "$(identify -format '%wx%h' "$f")" "$f"; done
sed -i "s/versionCode [0-9]*/versionCode ${APP_VERSION_CODE:-1}/; s/versionName \"[^\"]*\"/versionName \"${APP_VERSION:-1.0.0}\"/" android/app/build.gradle
(cd android && ./gradlew --no-daemon -q testReleaseUnitTest assembleRelease bundleRelease)
BT="$(ls -d "${ANDROID_HOME:?}"/build-tools/* | sort -V | tail -1)"; OUT=android/app/build/outputs
if [ -n "${ANDROID_KEYSTORE:-}" ]; then KS="$ANDROID_KEYSTORE"; ALIAS="${ANDROID_KEY_ALIAS:?}"; KIND=store
else
  KS="$HOME/.android/debug.keystore"; ALIAS=androiddebugkey; KIND="test"; export ANDROID_KEYSTORE_PASSWORD=android; mkdir -p "$HOME/.android"
  [ -f "$KS" ] || keytool -genkeypair -keystore "$KS" -storepass android -alias $ALIAS -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Android Debug,O=Android,C=US" 2>/dev/null
fi
"$BT/zipalign" -f -p 4 $OUT/apk/release/app-release-unsigned.apk aligned.apk
"$BT/apksigner" sign --ks "$KS" --ks-pass env:ANDROID_KEYSTORE_PASSWORD --ks-key-alias "$ALIAS" --out ProjectTracker.apk aligned.apk; rm -f aligned.apk
jarsigner -keystore "$KS" -storepass:env ANDROID_KEYSTORE_PASSWORD -sigalg SHA256withRSA -digestalg SHA-256 -signedjar ProjectTracker.aab $OUT/bundle/release/app-release.aab "$ALIAS" >/dev/null
"$BT/apksigner" verify ProjectTracker.apk && echo "Built ProjectTracker.apk and ProjectTracker.aab, signed with the $KIND key."
