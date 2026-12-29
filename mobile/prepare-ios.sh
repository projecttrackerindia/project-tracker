#!/usr/bin/env bash
# Makes the Xcode project for iPhone and iPad (Mac with Xcode 26+ and Node 22+). Then: npx cap open ios, choose the team, Archive.
set -euo pipefail
cd "$(dirname "$0")"
npm ci --no-audit --no-fund
rm -rf ios; npx cap add ios; npx cap sync ios
python3 patch.py ios
cp icons/icon-1024.png ios/App/App/Assets.xcassets/AppIcon.appiconset/AppIcon-512@2x.png
for f in ios/App/App/Assets.xcassets/Splash.imageset/*.png; do cp icons/splash.png "$f"; done
echo "The Xcode project is in mobile/ios/App."
