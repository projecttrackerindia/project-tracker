"""Adds to the generated Android or iPhone project what this app needs and Capacitor doesn't set."""
import pathlib, plistlib, shutil, sys

if sys.argv[1] == 'android':
    main = pathlib.Path('android/app/src/main')
    m = main / 'AndroidManifest.xml'
    x = m.read_text()
    # Nothing of the app goes into Google's cloud backup or to another phone: the person signs in there.
    assert 'android:allowBackup="true"' in x
    m.write_text(x.replace('android:allowBackup="true"', 'android:allowBackup="false" android:fullBackupContent="false" android:dataExtractionRules="@xml/no_backup"'))
    (main / 'res/xml/no_backup.xml').write_text('<?xml version="1.0" encoding="utf-8"?>\n<data-extraction-rules>\n' + ''.join(
        f'  <{k}>' + ''.join(f'<exclude domain="{d}" path="."/>' for d in ('root', 'file', 'database', 'sharedpref', 'external')) + f'</{k}>\n' for k in ('cloud-backup', 'device-transfer')) + '</data-extraction-rules>\n')
    # Notifications: our own small plugin and receiver (native/java), the app's own sounds, and nothing at Google until the person says yes.
    java = 'java/in/projecttracker/app'
    for where, to in (('java', main / java), ('test', pathlib.Path('android/app/src/test') / java), ('device', pathlib.Path('android/app/src/androidTest') / java)):
        to.mkdir(parents=True, exist_ok=True)
        for f in pathlib.Path('native', where).glob('*.java'): shutil.copy(f, to)
    shutil.copytree('native/res', main / 'res', dirs_exist_ok=True)
    (main / 'res/raw').mkdir(exist_ok=True)
    for f in pathlib.Path('../app/public/sounds').glob('*.mp3'): shutil.copy(f, main / 'res/raw')
    x = m.read_text().replace('<application', '<application android:name=".TrackerApp"', 1).replace('    </application>', '''        <service android:name=".PushService" android:exported="false">
            <intent-filter><action android:name="com.google.firebase.MESSAGING_EVENT" /></intent-filter>
        </service>
        <receiver android:name=".PressReceiver" android:exported="false" />
        <meta-data android:name="firebase_messaging_auto_init_enabled" android:value="false" />
    </application>''', 1).replace('</manifest>', '''    <uses-permission android:name="android.permission.POST_NOTIFICATIONS" />
    <uses-permission android:name="android.permission.VIBRATE" />
</manifest>''', 1)
    m.write_text(x)
    g = pathlib.Path('android/app/build.gradle')
    g.write_text(g.read_text().replace("    implementation project(':capacitor-android')", "    implementation project(':capacitor-android')\n    implementation 'com.google.firebase:firebase-messaging:25.1.3'\n    androidTestImplementation platform('org.jetbrains.kotlin:kotlin-bom:1.8.22')", 1))
    v = pathlib.Path('android/variables.gradle')
    v.write_text(v.read_text().replace('minSdkVersion = 24', 'minSdkVersion = 26')) # notification channels need Android 8
    for f in ('ic_launcher', 'ic_launcher_round'):
        (main / f'res/mipmap-anydpi-v26/{f}.xml').write_text('<?xml version="1.0" encoding="utf-8"?>\n<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">\n'
            '  <background android:drawable="@mipmap/ic_launcher_background"/>\n  <foreground android:drawable="@mipmap/ic_launcher_foreground"/>\n</adaptive-icon>\n')
else:
    p = pathlib.Path('ios/App/App/Info.plist')
    d = plistlib.loads(p.read_bytes())
    # iOS closes an app that opens the camera or photos without saying why.
    d['NSCameraUsageDescription'] = 'To take a photo or video that you attach to a task or message.'
    d['NSMicrophoneUsageDescription'] = 'To record sound with a video that you attach to a task or message.'
    d['NSPhotoLibraryUsageDescription'] = 'To choose photos and videos that you attach to a task or message.'
    p.write_bytes(plistlib.dumps(d))
