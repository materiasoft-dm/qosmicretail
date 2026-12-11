# Android signing key

`mercurius.keystore` (alias `mercurius`, password in `keystore-password.txt`) signs every Android build of
the Mercurius app. Android only updates an installed app from an APK signed with the same key, so
**never replace or lose it**: a new key means uninstalling the app on every device first (which would
lose sales not yet sent).

Kept in this private repo by DM's choice (2026-12-11), so builds work without setup. Anyone who can
read the repo can sign an APK that updates Mercurius on the devices. To move it out of the repo later,
add the same file (base64) and password as secrets `ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASSWORD`
(the workflow prefers them) and delete these files — keep the same key.
