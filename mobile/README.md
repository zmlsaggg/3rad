# 3rad Mobile (Android + macOS + iOS simulator)

The mobile app now shares browser logic with the Windows project instead of only opening the hosted start page:

- Shared search-engine catalog (41 engines, including Mail.ru, Rambler, specialist and Tor search entries).
- Multiple tabs, address/search, Back/Forward/Reload, session restore and local visit history.
- Native settings for tracker protection, NoScript-style JavaScript restrictions, trusted domains, HTTPS-only, third-party cookie blocking and notifications. The mobile UI does not expose a Do Not Track toggle because MAUI native WebViews do not provide a uniform way to add that HTTP header to all subresource requests.
- Native notification permission and local test notification on Android and Apple platforms.
- Android WebView privacy defaults: Safe Browsing, block mixed content, block local file/content access, disable third-party cookies, and intercept known tracker hosts while retaining MAUI navigation callbacks.
- WKWebView JavaScript policy for iOS and Mac Catalyst.

## Engine architecture

3rad uses the native MAUI WebView for external pages:
- Android: Android System WebView (Chromium; version depends on the system WebView provider).
- macOS: Mac Catalyst with WKWebView (WebKit).
- iOS Simulator: WKWebView.
- Windows desktop remains the separate WPF + WebView2 application.

MAUI HybridWebView remains a suitable component for packaged internal HTML/JS pages and a C#↔JavaScript bridge. It is not a shared browser engine; external pages still use each platform's native WebView.

## Deliberate platform limits

The mobile app does **not** yet run Tor or load .onion domains. It blocks .onion navigation so those hostnames are not sent to ordinary DNS. The Windows Tor Expert Bundle cannot be reused as an Android/macOS binary. A mobile Tor integration requires a separate native Arti/Orbot integration and proxy hand-off, which needs its own security review.

Chrome CRX extensions are also not supported by Android WebView or WKWebView. The desktop extension manager remains Windows-only. Download handling and password-vault migration to platform SecureStorage are future parity work; mobile settings/history do not store passwords or session secrets.

## Builds and signing

GitHub Actions builds:
- Android preview APK and SHA-256 checksum attached directly to every matching GitHub Release as `3rad-android-preview.apk` and `.sha256`.
- iOS Simulator .app ZIP (CI artifact).
- Mac Catalyst arm64 .app ZIP (CI artifact).

The Android APK is a sideloadable CI preview build, not a Play Store release; it is signed with the CI build key and is not suitable for seamless updates across unrelated builds. A persistent Android release keystore is required for stable upgrade identity. The Mac Catalyst artifact is unsigned and intended for CI inspection/smoke testing. A user-installable macOS package/notarized app and iPhone IPA/App Store release require Apple Developer signing identities, provisioning profiles and notarization/signing secrets.

## Local data

Settings use MAUI Preferences. History and session data are stored in the app's private data directory. No passwords are saved in the mobile browser yet; do not enter credentials into a shared test build on untrusted devices.
