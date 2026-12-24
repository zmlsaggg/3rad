# 3rad

A lightweight Chromium-based desktop browser for Windows, built with WPF and Microsoft Edge WebView2.

## Why this stack

3rad uses the WebView2 Evergreen Runtime already shared with Microsoft Edge instead of shipping a second Chromium browser or an Electron runtime. The native shell stays small; Chromium handles page rendering and site isolation. DuckDuckGo is the default search engine; Google, Yandex, Bing and Brave can be selected in Settings.

## Included protection

- **SponsorBlock** — skips community-submitted sponsor segments on YouTube.
- **uBlock Origin Lite** — declarative ad and tracker filtering.
- **WebView2 Tracking Prevention** — selectable Off / Basic / Balanced / Strict levels.
- **NoScript-style controls** — optional JavaScript blocking with strict or third-party-script-only mode and a per-user trusted-site list; disabled by default.
- **Do Not Track** — optional `DNT: 1` request header.

The two extensions are downloaded from the Chrome Web Store update service during CI builds. Their versions and switches are on the extensions page. Their source and licenses remain with their respective upstream projects.

## Extensions

Browser menu → **Расширения** (or `3rad://extensions`) is a catalog of Chrome Web Store extensions in the browser's own design: popular ones, categories, search, and a page for each extension with its pictures, description and requested access.

- `Services/ExtensionStore.cs` asks the store directly from the user's device, without an account or a 3rad server. It uses the interface of the store's website, which Google does not document: if Google changes it, the catalog stops loading until 3rad is adapted, while installed extensions keep working.
- `Security/CrxPackage.cs` verifies every downloaded package before unpacking it: its signature must be valid and must belong to the extension's ID.
- `Services/ExtensionManager.cs` installs, updates, switches and removes extensions. Built-in ones can be switched off but not removed.
- Updates are looked for at most once a day while the browser runs, and on request with **Проверить обновления**. This is also how the filter lists of uBlock Origin Lite stay current.

Pin enabled extensions from the Installed page: their icons appear next to Downloads and open their popup/options from the toolbar. WebView2 has no native popup anchored to a WPF toolbar button, so these extension views open in a browser tab. Popups that act on the current page see their own tab instead of the site. Themes and extensions that need interfaces missing from WebView2 are not supported.

## Tor and onion services

3rad can run the official Windows Tor Expert Bundle as a local client and route only `.onion` destinations through a SOCKS5 proxy. Regular web traffic is not sent through Tor. The Expert Bundle is downloaded from the Tor Project distribution server on demand; the local bridge list supports obfs4, Snowflake, WebTunnel and meek_lite pluggable transports. Obtain bridges from <https://bridges.torproject.org/> or the Tor Project's published channels.

This is onion routing, not Tor Browser: WebView2 does not inherit Tor Browser's anti-fingerprinting, first-party isolation, or other privacy hardening. Do not treat ordinary clearnet tabs as anonymous because Tor is installed. Onion addresses use HTTP by default because v3 onion services provide their own end-to-end authentication and do not require HTTPS.

The search-engine catalog includes general, privacy, regional, specialist, and Tor indexes. Onion search engines require the local Tor connection to be running.

## Extra browser controls

Settings include a searchable multi-category search engine catalog, DNT, tracking-protection levels, optional NoScript-style JavaScript restrictions (off by default), trusted script sites, session restore, and a per-download Save As prompt.

## Memory strategy

- WebViews are created lazily when a tab is first selected.
- By default, inactive tabs are suspended after 120 seconds: scripts and timers stop, and Windows can reclaim the renderer's memory. The page and its Back/Forward history are kept, and tabs playing audio are left alone. The timeout and this behavior can be changed in Settings.
- All tabs share one WebView2 environment and profile.
- No Electron, Node.js runtime, bundled Chromium, or always-running adblock process.

## AI panel

Settings → ИИ turns on a side panel with Claude, ChatGPT, Gemini, Grok, DeepSeek, Perplexity, Copilot, Qwen, Kimi, Mistral and Alice. The panel shows each service's own website, and the user signs in there with their own account. There are no API keys, and 3rad does not send prompts or session data anywhere itself.

- The panel is off by default. Its WebView is created when the panel opens and disposed when it closes, so a closed panel has no page in memory. Switching services reuses the same WebView.
- Services can be hidden one by one. For services with a known sign-in cookie, Settings shows whether the user is signed in: it checks whether the cookie exists and does not use its value. Signing out deletes the service's cookies.
- `Services/AiServices.cs` lists the services.

Pages that open a sign-in window get a real tab connected to the page that opened it, and the tab closes itself when sign-in ends.

## Image generation

The start page has an **Изображения** mode alongside Search. It exposes four provider choices as Variant 1–4, without third-party brand names in the interface. Generation runs in the cloud: it does not use WebGPU or download local model weights.

- **Variant 1** uses the anonymous Pollinations Classic image route. It needs no sign-in or key, but is shared and rate-limited (currently about one image per 45 seconds per IP), fits output within a 768×768 area, and may add a watermark.
- **Variant 2** calls the public FLUX.1 Schnell Hugging Face Space. No developer token is embedded; the public Space may queue requests, rate-limit, or become unavailable.
- **Variant 3** uses GPT Image through Puter.js. The user may need to sign in, and generation can consume their own service limits or credits.
- **Variant 4** uses AI Horde anonymously. It needs no registration or personal API key, but anonymous requests have the lowest queue priority; wait times vary with volunteer workers and load.

On Windows, Variants 1, 2 and 4 are requested by the native C# service over HTTPS through the WebView2 message bridge. Variant 3 uses Puter.js within the browser profile. The public GitHub Pages page uses the browser APIs directly.

After a successful generation, 3rad creates a share link such as `https://zmlsaggg.github.io/3rad/generated/<id>` and updates the visible address on the start page. The ID is generated locally, so share links do not depend on a public numbering service. The route stays on the 3rad domain; its query carries either a PixelVault CDN URL (`u`) or a TempFile file ID (`f`), plus the exact expiry timestamp (`e`), because GitHub Pages is static and has no database lookup for generated files. 3rad uploads an optimized image anonymously to PixelVault first, then tests that the returned public CDN URL actually loads as an image. If the CDN is unreachable, the provider rejects the upload, or a source blocks browser CORS, it falls back to TempFile.org's local-upload or URL-import API. If both hosts fail, the generated image remains in the local preview and the UI reports that publication failed. Old numbered and `unlisted` links remain supported.

## Build

End users need only Windows 10/11 and the single `3rad-Setup.exe` file from GitHub Releases. No ZIP extraction or manual .NET runtime installation is required.

The **Загрузки** toolbar button opens a full in-tab download page with search, status filters, progress, cancel/resume actions, file open and Explorer reveal. It lists files downloaded by 3rad (not unrelated files from the Windows Downloads folder); the files themselves stay in the standard Windows Downloads folder. **История** is another full in-tab page (also `Ctrl+H`) that combines visits made in 3rad with imported browser history.

Velopack installs 3rad per-user under `%LocalAppData%\zmlsaggg.3rad`. The app ships with the .NET 10 runtime, and Velopack bootstraps the WebView2 Evergreen Runtime when it is missing. The browser profile remains in the separate `%LocalAppData%\3rad` folder, so app updates do not replace cookies, history, settings, extensions or downloads.

A pre-Velopack build can use its existing in-app updater once to migrate to the new setup; this one-time transition may show the old installer's UAC prompt. After confirming the new per-user copy works, the old Program Files installation can be uninstalled. Updates from the Velopack build are applied without an installer wizard or UAC.

For local development:

```powershell
pwsh ./scripts/Download-Extensions.ps1
pwsh ./scripts/Prepare-Branding.ps1
dotnet restore ./src/3rad/3rad.csproj
pwsh ./scripts/Build-Velopack.ps1 -Version 0.1.0
```

GitHub Actions publishes `3rad-Setup.exe`, `Update.exe`, `releases.win.json`, and the full/delta NuGet packages to each successful main-branch release. The small `3rad-update.json` and setup checksum are kept temporarily so already-installed pre-Velopack builds can migrate. Pull requests run the complete packaging build without publishing releases.

For automatic Release publishing, enable **Settings → Actions → General → Workflow permissions → Read and write permissions** in the repository. If organization policy prevents this, create a token with repository Contents read/write access and add it as the Actions secret `RELEASE_TOKEN`.

## Visual design

The window, its menu and the built-in pages share one matte finish: the theme color plus a fine noise texture (`web/noise.png`). `MatteBrush` bakes the noise into opaque brushes once per theme change, so there is no blur process or per-frame effect. Icons come from Segoe Fluent Icons, with Segoe MDL2 Assets as the Windows 10 fallback.

`web/base.css` holds the colors of the public search page. Inside the browser, `PagePalette` replaces them with colors derived from the active theme and corrects small text to at least 4.5:1 contrast.

## Start page and 3rad Search

`web/index.html` is both the browser's start page and the public search page at <https://zmlsaggg.github.io/3rad/>. A query opens the full results of a real search engine: the public page uses DuckDuckGo, the browser uses the engine chosen in Settings. The address bar searches the same way. 3rad runs no search server and needs no API key; DuckDuckGo results take the page colors through its documented URL parameters, with its branding and ads left in place.

`https://zmlsaggg.github.io/3rad/?q=...` goes straight to the results, so the page can be added to other browsers as a search engine with the address `https://zmlsaggg.github.io/3rad/?q=%s`.

`.github/workflows/pages.yml` publishes the `web` folder on pushes to `main` that change it.

Inside the browser the built-in pages are answered from app resources and behave like any other in the Back/Forward history:

- Settings and extensions use the browser's own scheme, `threerad://app/`. Extensions and filter lists only work on web addresses, so they cannot block or change these pages.
- The start page uses the reserved address `https://0.3.3.3/`. Image generation needs a web address: Puter refuses sign-in from other schemes. It also loads a third-party script, and a separate origin keeps that script away from the pages that control the browser. The former address `0.0.0.1` is blocked by EasyPrivacy.

Settings and extensions can send messages that change the browser; the start page can only ask for an image.

## In-app updates

3rad checks the GitHub Releases feed through Velopack at startup and every six hours while it stays open. When a newer version is available, the update arrow appears in the toolbar and the browser menu offers the update action. Choosing it downloads the best available delta chain in the background and displays progress in the existing browser UI. Velopack verifies package checksums, applies the update through its helper process and restarts 3rad; there is no separate installer wizard.

Delta packages are generated between releases. Velopack can combine several deltas or fall back to a full package when that is faster or the user's local base package is missing. The first release after the old Inno pipeline is a full package because the previous releases contain no Velopack feed; subsequent releases can provide delta updates. The feed and packages remain hosted on GitHub Releases, so no 3rad update server or API key is required.

The per-user installer and updater do not need UAC. This does not disable SmartScreen or Windows reputation warnings, and is not a substitute for code signing.

## Appearance and themes

Nine local themes are built in: Classic, Aurora, Cyberpunk, Deep Ocean, Sakura, Mint Condition, Sunset Drive, Lavender Dream, and Terminal Green. Open the browser menu → **Оформление** and pick one; it applies at once to the window and all open built-in pages.

Theme choice and the animation preference are stored in the encrypted app settings. Animations run only when a tab or the menu opens; there are no looping effects.

## Security and cryptography

- HTTPS-only mode is enabled by default. Top-level HTTP navigation and HTTP redirects are upgraded to HTTPS; certificate errors are not bypassed. TLS 1.0/1.1 are disabled through the WebView2 Chromium minimum-version switch; TLS 1.2 and newer remain available.
- 3rad-owned settings are stored as AES-256-GCM authenticated ciphertext. The random AES key is protected for the current Windows user with DPAPI. Existing plaintext `settings.json` is migrated on first launch.
- BLAKE3 and SHA-256 are available in Settings to calculate streaming file checksums.
- An Argon2id password-hashing helper is included for a future 3rad-owned password/secret feature. It is not a reversible encryption and is not used to replace website password handling.
- WebView2's own browser profile (history, cookies, cache and site data) is managed by the Chromium runtime and is **not** encrypted by 3rad's AES settings store. DPAPI CurrentUser also does not protect data from malware running as the same Windows user.

## Browser data import

Settings → **Импорт данных** detects profiles for Google Chrome, Microsoft Edge, Brave, Yandex Browser, Opera, Opera GX and Vivaldi. You can import visit history, cookies and passwords into the 3rad profile. History is merged into the local searchable history database; cookies are added to WebView2's profile; passwords are stored in the local encrypted vault.

Recent Chromium releases use App-Bound Encryption for some cookies and saved passwords. 3rad does not bypass that protection: values marked with the App-Bound format are counted and skipped. For passwords the importer also accepts the standard CSV export from Chrome/Edge/Yandex-compatible managers. CSV contains plaintext passwords; delete the export file after a successful import. For legacy profiles using the older DPAPI/AES encryption, direct import may work when Windows is signed in as the same user. Close the source browser before importing for the most complete database snapshot.

Use **Пароли для сайта** in the browser menu or `Ctrl+Shift+P` to choose a matching imported account and fill the current page. The password is not injected automatically; it is inserted only after the user picks an account.

## Settings

Open the browser menu → **Настройки**, press **Ctrl+,** or type `3rad://settings`. Settings are a full page in a tab, and every change is saved immediately: search engine, theme, animations, tracker protection, HTTPS-only mode, memory saver, file checksums, browser-data import, the AI panel and updates.

## Shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+L | Focus address bar |
| Ctrl+T | New tab |
| Ctrl+W | Close tab |
| Ctrl+J | Downloads |
| Ctrl+H | History |
| Ctrl+Shift+P | Choose a saved password for the current site |
| Ctrl+R / F5 | Reload |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Alt+Left / Alt+Right | Back / forward |
| Enter in address bar | Navigate or search |

## Mobile preview

The first cross-platform shell lives in `mobile/3rad.Mobile`. It reuses the hosted start page inside a native .NET MAUI WebView and shares web updates with the desktop browser. GitHub Actions builds an Android APK preview and an iOS Simulator app when the mobile shell or shared web UI changes. These are foundation builds, not feature-complete browser ports. A persistent Android signing key is needed for seamless APK updates; an Apple Developer signing identity and provisioning profile are required for an installable iOS IPA.

## Third-party components

- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)
- [SponsorBlock](https://github.com/ajayyy/SponsorBlock) — GPL-3.0
- [uBlock Origin Lite](https://github.com/gorhill/uBlock) — GPL-3.0

3rad's native application source is Copyright (c) 2026 zmlsaggg. All rights reserved. Third-party components retain their own licenses.
