# Project Tracker for Android and iPhone

One wrapper (Capacitor), two apps. Both open https://app.projecttracker.in in a native shell, so a change to the web app is in the
phone apps at once. Only a change in this folder needs a new store version.

| | Android | iPhone and iPad |
|---|---|---|
| Build | `bash build-android.sh` → `ProjectTracker.apk` (test), `ProjectTracker.aab` (Google Play) | `bash prepare-ios.sh`, then Xcode: Archive |
| Needs | Node 22, JDK 21, Android SDK 36, ImageMagick | A Mac with Xcode 26, Node 22 |
| Signing | `ANDROID_KEYSTORE`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`; without them a test key | The Apple Developer team, in Xcode |

`android/` and `ios/` are made by the scripts and aren't committed; what they need beyond Capacitor's defaults is in `patch.py`.
GitHub builds both and opens them on simulated phones (`.github/workflows/mobile.yml`); the screenshots are kept with the run.
For each store version raise `APP_VERSION` and `APP_VERSION_CODE`.

## What is different inside the app

All of it is in `app/src/phone.ts`; look for `inApp()` elsewhere.

- Files are handed to the phone's own sheet (save, open with, send).
- Android's Back closes what is open, then goes back, and leaves the app from Home.
- No prices and no buying, and no hint where to buy: both stores require this when their own billing isn't used.
- Other websites (a Meet call, a link in a message) open outside the app, so they never reach the native functions.
- The app isn't part of Google's backup. It asks for notifications only when someone turns them on, and for camera and photos when used.

## Notifications (Android)

Google's Firebase brings them, sealed: the phone makes up a key, only it and our server have it, and `PushService` opens the text on the
phone (`Sealed.java`, `PhonePush.cs`; both sides test the same example). Nothing of Firebase runs before someone turns notifications on.
The server hands the app its Firebase settings (`/api/push/phone`), so they aren't in this repository or in the app file.
Set up once with `deploy/side-by-side/phone-push.sh`, then `go-live.sh`. A phone that signs out or switches off throws its key away.

## Still to do before the stores

1. Notifications on iPhone: an Apple push key and sending to Apple from the API (needs the Apple developer account).
2. Report a message and block a person in chat: Apple asks for both where people write to each other.
3. The privacy policy and terms without placeholders, and a page that says how to delete an account.
4. A store key for Android. Keep it and its password outside this repository, in two places.
5. Links in emails that open the app: `assetlinks.json` and `apple-app-site-association`, once the store keys exist.
