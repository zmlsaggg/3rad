# 3rad Mobile (preview)

This is the first cross-platform shell for the 3rad mobile port. It wraps the shared public 3rad start page in a native .NET MAUI WebView and adds a compact address/search bar with Back, Forward and Reload navigation.

It is intentionally a small foundation, not feature parity with the Windows browser yet. Desktop-only functionality such as extension management, native downloads UI, the AI side panel and profile sync will be ported in separate steps.

## Builds

- Android: GitHub Actions builds an APK artifact for device smoke testing. A stable release/update channel needs a persistent Android signing keystore stored as GitHub Actions secrets; do not install a different CI-signed APK over a previous signing identity.
- iOS: GitHub Actions builds an iOS Simulator `.app` artifact. A device-installable IPA and App Store release require an Apple Developer signing identity, provisioning profile and related secrets.

The mobile shell points at the same hosted 3rad page, so start-page and image-generator web changes are shared. The app reloads that shared web experience whenever its start page is opened; a later native release can therefore pick up the same Pages deployment without waiting for a separate mobile UI release.
