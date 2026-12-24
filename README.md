# 3rad

A lightweight Chromium-based desktop browser for Windows, built with WPF and Microsoft Edge WebView2.

## Why this stack

3rad uses the WebView2 Evergreen Runtime already shared with Microsoft Edge instead of shipping a second Chromium browser or an Electron runtime. The native shell stays small; Chromium handles page rendering and site isolation. DuckDuckGo is the default search engine; Brave Search can be selected in Settings.

## Included protection

- **SponsorBlock** — skips community-submitted sponsor segments on YouTube.
- **uBlock Origin Lite** — declarative ad and tracker filtering.
- **WebView2 Tracking Prevention** — browser-level tracker protection (Strict by default).
- Extensions are downloaded from the Chrome Web Store update service during CI builds and installed into the 3rad profile as local unpacked extensions. Their source and licenses remain with their respective upstream projects.

## Memory strategy

- WebViews are created lazily when a tab is first selected.
- By default, inactive tabs are disposed after 120 seconds. Their last URL and title are retained and restored when the tab is reopened. The timeout and this behavior can be changed in Settings.
- All tabs share one WebView2 environment and profile.
- No Electron, Node.js runtime, bundled Chromium, or always-running adblock process.

The memory saver trades page state (for example, an unsent form) for lower memory use when a tab is evicted. Turn it off from the browser menu if that trade-off is not desirable.

## Build

End users need only Windows 10/11 and the single `3rad-Setup.exe` file from GitHub Releases. No ZIP extraction or manual runtime installation is required.

The Inno Setup installer bundles the browser, SponsorBlock, uBlock Origin Lite, the .NET 10 Desktop Runtime installer, and the WebView2 Evergreen bootstrapper. Before copying or launching the WebView2 bootstrapper, Setup checks Microsoft's Runtime registration in both HKLM and HKCU and in both 32-bit and 64-bit registry views; an existing Runtime is reused, so repeat installs do not download or reinstall it. Setup locates an existing 3rad installation from its uninstall/App Paths registration and checks existing `3rad.exe` locations under Program Files (including `D:\\Program Files`). When found, the previous directory is selected automatically and the destination page is skipped, so the application files are updated in place. The same AppId and uninstall registration are retained. A running browser is offered for graceful closure before files are replaced. The browser profile is stored separately in `%LocalAppData%\\3rad`; the installer and uninstaller do not remove that profile.

For local development:

```powershell
pwsh ./scripts/Download-Extensions.ps1
pwsh ./scripts/Prepare-Branding.ps1
dotnet restore ./src/3rad/3rad.csproj
dotnet publish ./src/3rad/3rad.csproj -c Release -r win-x64 --self-contained false -o ./artifacts/3rad
choco install innosetup --no-progress -y
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" "/DAppVersion=0.1.0" ./setup/3rad.iss
```

GitHub Actions publishes `3rad-Setup.exe` and its SHA-256 checksum to every successful main-branch release. Pull requests run the build but do not publish releases.

For automatic Release publishing, enable **Settings → Actions → General → Workflow permissions → Read and write permissions** in the repository. If organization policy prevents this, create a token with repository Contents read/write access and add it as the Actions secret `RELEASE_TOKEN`.

## Visual design

The native shell uses a compact custom title bar with tabs and window controls integrated into one row, plus the Windows 11 DWM Mica backdrop for the main window and transient Acrylic for settings and theme dialogs on Windows 11 22H2 or newer. Older Windows versions use an opaque theme fallback. The tab strip, toolbar, address field and settings cards use subdued translucent surfaces, soft borders and neutral accent colors. No always-running blur process or third-party visual framework is used.

## Start page and 3rad Search

New tabs open a locally rendered 3rad page using the browser's bundled logo. The page takes its colors from the active browser theme, light or dark, and restyles open tabs in place when the theme changes; small text and links are adjusted to at least 4.5:1 contrast. Search queries from this page or the address bar are handled in the native C# layer with asynchronous HTTP requests directly from the user's device; there is no 3rad search server, API key, or separate search process.

The in-page results combine DuckDuckGo Instant Answers (when available) and Russian Wikipedia article matches. The full web index is not exposed by the free DuckDuckGo Instant Answer API, so the **Весь интернет** button opens the selected full-search provider (DuckDuckGo or Brave Search) instead of pretending that the limited instant-answer response is a complete web SERP. The interface displays source attribution and links for returned material.

Requests are sent only after the user submits a query. DuckDuckGo and Wikipedia lookups run concurrently with a 6-second timeout; a new query or navigation cancels obsolete work. Provider failures or rate limits leave the browser usable and the full-web-search button available. This avoids blocking the browser UI, but cannot eliminate network latency or guarantee that third-party providers will always respond.

DuckDuckGo's Instant Answer API is documented as a limited answers API, not a full search-results API. Its published usage requirements include attribution, a descriptive `t` parameter, and non-commercial use unless DuckDuckGo grants written approval. See [DuckDuckGo Instant Answer API requirements](https://duckduckgo.com/api). Wikipedia requests use the [MediaWiki Action API](https://www.mediawiki.org/wiki/API:Search) and a descriptive User-Agent; Wikimedia applies rate limits, so the built-in results are best-effort rather than unlimited.

## In-app updates

3rad checks the latest GitHub Release in the background at startup and every six hours while it stays open, never more often than once per six-hour interval. The check downloads a small `3rad-update.json` asset through GitHub's documented `releases/latest/download` URL; it does not call the GitHub REST API and needs no API token or 3rad backend. When a newer version is available, an update arrow appears in the toolbar and the browser menu offers the update action.

The installer itself is downloaded only after the user chooses to update. 3rad verifies its SHA-256 against the release manifest before launching it, and pins the download URL to that exact release tag. The existing Inno Setup installer then updates the application in the current install directory. Browser data remains in `%LocalAppData%\3rad` and is not included in the update payload.

Because the current installer targets `Program Files`, Windows may request UAC approval. The update opens the normal installer UI; on its final page, keep **Запустить 3rad** checked to reopen the browser. The updater does not disable SmartScreen, remove Mark-of-the-Web, or guarantee that Windows reputation warnings will never appear. Downloading updates inside the app is not a substitute for code signing or publisher reputation.

## Appearance and themes

The built-in **Theme Store** contains nine local themes: Classic, Aurora, Cyberpunk, Deep Ocean, Sakura, Mint Condition, Sunset Drive, Lavender Dream, and Terminal Green. Themes preview the tab strip, toolbar, address field, surfaces, and accent colors before applying. No theme downloads, background services, or extra browser processes are needed.

Open the gear menu → **Магазин тем…**, or use Settings → Appearance. Theme choice and the micro-animation preference are stored in the encrypted app settings. Optional micro-animations run only on interaction (button hover, theme-card hover, and new-tab appearance); there are no looping or always-on effects.

## Security and cryptography

- HTTPS-only mode is enabled by default. Top-level HTTP navigation and HTTP redirects are upgraded to HTTPS; certificate errors are not bypassed. TLS 1.0/1.1 are disabled through the WebView2 Chromium minimum-version switch; TLS 1.2 and newer remain available.
- 3rad-owned settings are stored as AES-256-GCM authenticated ciphertext. The random AES key is protected for the current Windows user with DPAPI. Existing plaintext `settings.json` is migrated on first launch.
- BLAKE3 and SHA-256 are available in Settings to calculate streaming file checksums.
- An Argon2id password-hashing helper is included for a future 3rad-owned password/secret feature. It is not a reversible encryption and is not used to replace website password handling.
- WebView2's own browser profile (history, cookies, cache and site data) is managed by the Chromium runtime and is **not** encrypted by 3rad's AES settings store. DPAPI CurrentUser also does not protect data from malware running as the same Windows user.

## Settings

Open the gear menu or press **Ctrl+,** to choose DuckDuckGo / Brave Search, select a theme from the built-in Theme Store, toggle micro-animations, enable or disable strict tracker protection, and configure the memory saver. The default toolbar no longer displays prefilled Google / YouTube / GitHub / Reddit bookmarks.

## Shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+L | Focus address bar |
| Ctrl+T | New tab |
| Ctrl+W | Close tab |
| Ctrl+R / F5 | Reload |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Alt+Left / Alt+Right | Back / forward |
| Enter in address bar | Navigate or search |

## Third-party components

- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)
- [SponsorBlock](https://github.com/ajayyy/SponsorBlock) — GPL-3.0
- [uBlock Origin Lite](https://github.com/gorhill/uBlock) — GPL-3.0

3rad's native application source is Copyright (c) 2026 zmlsaggg. All rights reserved. Third-party components retain their own licenses.
