# 3rad device sync setup

3rad stores one encrypted merged snapshot (sync.bin) plus one encrypted snapshot per device (sync-<device-id>.bin) in Google's hidden appDataFolder. The per-device files are the conflict-safe source of truth; sync.bin is the merged convenience snapshot.

## Windows OAuth

1. In Google Cloud Console, enable the Google Drive API.
2. Create an OAuth client of type **Desktop app**. The Windows flow uses a loopback redirect on a random 127.0.0.1 port and PKCE S256.
3. Add these repository Actions secrets:
   - GOOGLE_CLIENT_ID
   - GOOGLE_CLIENT_SECRET
4. The Windows build workflow generates src/3rad/Secrets.cs before compiling. The generated values are embedded in the desktop executable. A desktop OAuth client secret is a public-client value and must not be treated as confidential; PKCE and user consent protect the authorization flow.
5. The refresh token is stored locally with Windows DPAPI (CurrentUser). It is never uploaded to Drive.

## Android OAuth and signing

Android uses Google Play Services AuthorizationClient, not a loopback listener. The SDK returns an access token for drive.appdata; 3rad requests it again before each sync, allowing Play Services to reuse/refresh its cached authorization. No Android refresh token is extracted or stored by the app. Google requires a publicly reachable server endpoint to exchange an Android offline authorization code for a refresh token; this project intentionally does not put a client secret in the APK.

The Android OAuth client is registered in Google Cloud against the app's package name and signing certificate:

- Package: io.github.zmlsaggg.threerad
- Create a stable release keystore and register its SHA-1 fingerprint as an Android OAuth client in Google Cloud.
- Add these Actions secrets to sign CI APKs with that same keystore:
  - ANDROID_KEYSTORE_BASE64
  - ANDROID_KEYSTORE_PASSWORD
  - ANDROID_KEY_ALIAS
  - ANDROID_KEY_PASSWORD
- The Android build prints the keystore SHA-1 fingerprint. Use that fingerprint when creating the Android OAuth client.

Example keystore creation (run locally and keep the file private):

```powershell
keytool -genkeypair -v -keystore 3rad-release.keystore -alias 3rad -keyalg RSA -keysize 2048 -validity 10000
keytool -list -v -keystore 3rad-release.keystore -alias 3rad
[Convert]::ToBase64String([IO.File]::ReadAllBytes("3rad-release.keystore"))
```

The last command prints the value for ANDROID_KEYSTORE_BASE64. Do not commit the keystore or its passwords.

## Encryption and merge behavior

- The user chooses a master password of at least 10 characters; the same password is entered on each device.
- The complete JSON payload is encrypted locally with AES-256-GCM. The key is derived with PBKDF2-HMAC-SHA256 (100,000 iterations) and a fresh random salt.
- History is merged by URL and latest visit timestamp.
- Passwords are merged by host + username and latest update timestamp.
- Cookies are merged by domain + path + name and a locally tracked change timestamp.
- A device writes its own snapshot before updating the merged sync.bin, so simultaneous devices do not rely on one shared last-writer-wins file.
- The master password is not stored. It cannot be recovered if lost.

## Android cookie fidelity

The public Android WebView CookieManager API exposes cookies per URL as a request header, but does not expose the original cookie flags, path/domain scope, or expiry metadata. Android sync therefore enumerates URLs in browser history and imports cookies conservatively (HttpOnly/session defaults). Some sites may require signing in again, and JavaScript-readable cookie behavior may differ. Windows WebView2 sync preserves the full cookie attributes. Exact cross-platform cookie fidelity would require replacing the Android WebView engine with one that exposes a complete cookie store.