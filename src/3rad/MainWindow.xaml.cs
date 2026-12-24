using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ThreeRad.Services;
using ThreeRad.Themes;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Text.Json;
using System.Windows.Threading;

namespace ThreeRad;

public partial class MainWindow : Window
{
    private const string NewTabUrl = "3rad://newtab";
    private const string NewTabHtml = """
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>3rad</title>
          <style>
            :root {
              color-scheme: __COLOR_SCHEME__;
              __THEME_VARIABLES__
              --shadow: 0 18px 54px rgba(27, 38, 51, .10);
            }
            * { box-sizing: border-box; }
            html, body { min-height: 100%; margin: 0; }
            body {
              display: flex;
              flex-direction: column;
              min-height: 100vh;
              color: var(--text);
              font-family: "Segoe UI", Arial, sans-serif;
              background:
                radial-gradient(ellipse at 50% 8%, var(--glow), transparent 56%),
                var(--page);
              background-attachment: fixed;
            }
            button, input { font: inherit; }
            button { cursor: pointer; }
            .topbar {
              display: flex;
              align-items: center;
              justify-content: space-between;
              gap: 16px;
              padding: 12px clamp(32px, 3vw, 48px);
            }
            .shell {
              width: min(1120px, calc(100% - 64px));
              margin: 0 auto;
              padding: 28px 0 34px;
            }
            .identity {
              display: inline-flex;
              align-items: center;
              gap: 10px;
              color: var(--text);
              font-size: 19px;
              font-weight: 720;
              letter-spacing: -.7px;
              user-select: none;
            }
            .identity img {
              width: 34px;
              height: 34px;
              object-fit: contain;
            }
            .identity .wordmark { line-height: 1; }
            .identity .search-tag {
              margin-left: 1px;
              padding: 5px 8px;
              border: 1px solid var(--stroke);
              border-radius: 8px;
              color: var(--muted);
              font-size: 11px;
              font-weight: 700;
              letter-spacing: 1px;
            }
            .top-actions {
              display: flex;
              align-items: center;
              gap: 16px;
            }
            .privacy-note {
              color: var(--muted);
              font-size: 13px;
            }
            .web-button {
              display: inline-flex;
              align-items: center;
              justify-content: center;
              gap: 8px;
              min-height: 38px;
              padding: 0 14px;
              border: 1px solid var(--stroke);
              border-radius: 12px;
              color: var(--text);
              background: var(--surface);
              font-size: 14px;
              transition: background .16s ease, transform .16s ease, border-color .16s ease;
              backdrop-filter: blur(16px);
            }
            .web-button:hover {
              background: var(--surface-strong);
              border-color: color-mix(in srgb, var(--accent) 35%, var(--stroke));
              transform: translateY(-1px);
            }
            .hero {
              width: min(740px, 100%);
              margin: 0 auto;
              padding: 5vh 0 8vh;
              text-align: center;
              transition: padding .2s ease;
            }
            .hero-mark {
              display: flex;
              justify-content: center;
              margin-bottom: 17px;
            }
            .hero-mark img {
              width: 82px;
              height: 82px;
              object-fit: contain;
              filter: drop-shadow(0 10px 24px rgba(30, 42, 58, .12));
            }
            .hero h1 {
              margin: 0;
              font-size: clamp(42px, 5vw, 58px);
              line-height: 1;
              font-weight: 730;
              letter-spacing: -3.4px;
            }
            .tagline {
              margin: 13px 0 29px;
              color: var(--muted);
              font-size: 16px;
            }
            .search-form {
              height: 66px;
              display: flex;
              align-items: center;
              gap: 12px;
              padding: 7px 8px 7px 23px;
              border: 1px solid var(--stroke);
              border-radius: 21px;
              background: var(--surface);
              box-shadow: var(--shadow), inset 0 1px rgba(255,255,255,.32);
              backdrop-filter: blur(22px);
              transition: border-color .16s ease, box-shadow .16s ease, transform .16s ease;
            }
            .search-form:focus-within {
              border-color: color-mix(in srgb, var(--accent) 48%, var(--stroke));
              box-shadow: var(--shadow), 0 0 0 4px var(--accent-soft);
              transform: translateY(-1px);
            }
            .search-symbol {
              flex: 0 0 auto;
              color: var(--muted);
              font-size: 22px;
            }
            .search-input {
              min-width: 0;
              flex: 1;
              border: 0;
              outline: 0;
              color: var(--text);
              background: transparent;
              font-size: 16px;
            }
            .search-input::placeholder { color: var(--muted); opacity: 1; }
            .submit-button {
              width: 50px;
              height: 50px;
              flex: 0 0 auto;
              border: 0;
              border-radius: 16px;
              color: var(--on-action);
              background: var(--action);
              font-size: 22px;
              transition: background .14s ease, transform .14s ease;
            }
            .submit-button:hover {
              background: color-mix(in srgb, var(--action) 84%, var(--on-action));
              transform: translateY(-1px);
            }
            .submit-button:focus-visible, .web-button:focus-visible {
              outline: 2px solid var(--accent);
              outline-offset: 2px;
            }
            .submit-button:active { transform: scale(.97); }
            .hero-hint {
              margin-top: 18px;
              color: var(--muted);
              font-size: 14px;
            }
            .hero-hint strong { color: var(--text); font-weight: 600; }
            .results {
              width: min(940px, 100%);
              margin: 0 auto;
            }
            .results[hidden], .hero[hidden] { display: none; }
            .results-head {
              display: flex;
              align-items: center;
              flex-wrap: wrap;
              justify-content: space-between;
              gap: 14px 20px;
              padding: 0 0 22px;
              border-bottom: 1px solid var(--stroke);
            }
            .result-search {
              flex: 1 1 320px;
              max-width: 430px;
              height: 48px;
              min-width: 250px;
              padding: 4px 5px 4px 15px;
              border-radius: 15px;
              box-shadow: none;
            }
            .result-search .search-input { font-size: 14px; }
            .result-search .submit-button {
              width: 36px;
              height: 36px;
              border-radius: 11px;
              font-size: 17px;
            }
            .results-head h2 {
              overflow-wrap: anywhere;
              margin: 0;
              font-size: 23px;
              font-weight: 650;
              letter-spacing: -.65px;
            }
            .results-head p {
              margin: 7px 0 0;
              color: var(--muted);
              font-size: 13px;
            }
            .result-columns {
              display: grid;
              grid-template-columns: minmax(0, 1fr) 290px;
              gap: 24px;
              align-items: start;
              padding-top: 22px;
            }
            .result-section { margin: 0 0 26px; }
            .section-title {
              display: flex;
              align-items: center;
              gap: 8px;
              margin: 0 0 12px;
              color: var(--muted);
              font-size: 12px;
              font-weight: 750;
              letter-spacing: .75px;
              text-transform: uppercase;
            }
            .section-dot {
              width: 7px;
              height: 7px;
              border-radius: 50%;
              background: var(--accent);
            }
            .answer-card, .result-card, .empty-card {
              display: block;
              padding: 17px 18px;
              border: 1px solid var(--stroke);
              border-radius: 16px;
              color: var(--text);
              background: var(--surface);
              box-shadow: 0 8px 24px rgba(25, 38, 54, .045);
              text-decoration: none;
              backdrop-filter: blur(14px);
            }
            .answer-card { border-color: color-mix(in srgb, var(--accent) 23%, var(--stroke)); }
            .answer-title {
              margin: 0 0 9px;
              font-size: 17px;
              font-weight: 650;
            }
            .answer-text {
              margin: 0;
              font-size: 14px;
              line-height: 1.7;
              white-space: pre-wrap;
            }
            .source-line {
              margin-top: 13px;
              color: var(--muted);
              font-size: 13px;
            }
            .source-line a {
              color: var(--accent);
              text-decoration: none;
            }
            .source-line a:hover { text-decoration: underline; }
            .result-list { display: grid; gap: 10px; }
            .result-card {
              padding: 14px 16px;
              transition: transform .14s ease, border-color .14s ease, background .14s ease;
            }
            .result-card:hover {
              transform: translateY(-1px);
              border-color: color-mix(in srgb, var(--accent) 38%, var(--stroke));
              background: var(--surface-strong);
            }
            .result-source {
              margin: 0 0 5px;
              color: var(--muted);
              font-size: 12px;
              font-weight: 650;
              letter-spacing: .3px;
            }
            .result-title {
              margin: 0;
              color: var(--accent);
              font-size: 15px;
              font-weight: 650;
              line-height: 1.45;
            }
            .result-snippet {
              margin: 6px 0 0;
              color: var(--muted);
              font-size: 13px;
              line-height: 1.55;
            }
            .empty-card {
              color: var(--muted);
              font-size: 14px;
              line-height: 1.6;
            }
            .result-footer {
              display: flex;
              flex-wrap: wrap;
              justify-content: space-between;
              gap: 10px;
              padding: 16px 0 0;
              border-top: 1px solid var(--stroke);
              color: var(--muted);
              font-size: 12px;
            }
            .result-footer a { color: var(--muted); text-decoration: none; }
            .result-footer a:hover { color: var(--accent); text-decoration: underline; }
            .loading {
              display: flex;
              align-items: center;
              gap: 10px;
              padding: 18px;
              border: 1px solid var(--stroke);
              border-radius: 15px;
              color: var(--muted);
              background: var(--surface);
              font-size: 14px;
            }
            .spinner {
              width: 15px;
              height: 15px;
              border: 2px solid var(--stroke);
              border-top-color: var(--accent);
              border-radius: 50%;
              animation: spin .75s linear infinite;
            }
            @keyframes spin { to { transform: rotate(360deg); } }
            @media (max-width: 720px) {
              .shell { width: calc(100% - 32px); }
              .topbar { padding: 10px 16px; }
              .privacy-note { display: none; }
              .result-columns { grid-template-columns: 1fr; gap: 0; }
              .results-head { align-items: flex-start; }
              .results-head h2 { font-size: 18px; }
              .web-button { min-height: 35px; padding: 0 10px; font-size: 13px; }
              .hero-mark img { width: 70px; height: 70px; }
            }
            @media (prefers-reduced-motion: reduce) {
              *, *::before, *::after { animation: none !important; transition: none !important; }
            }
          </style>
        </head>
        <body>
          <header class="topbar">
            <div class="identity">
              <img src="__LOGO_DATA_URI__" alt="" onerror="this.style.display='none'">
              <span class="wordmark">3rad</span>
              <span class="search-tag">SEARCH</span>
            </div>
            <div class="top-actions">
              <span class="privacy-note">Поиск выполняется с вашего устройства</span>
              <button class="web-button" id="web-search-top" type="button">Весь интернет <span>↗</span></button>
            </div>
          </header>

          <main class="shell">
            <section class="hero" id="hero">
              <div class="hero-mark">
                <img src="__LOGO_DATA_URI__" alt="" onerror="this.style.display='none'">
              </div>
              <h1>3rad</h1>
              <p class="tagline">Поиск без лишнего. В вашем браузере.</p>
              <form class="search-form" id="search-form">
                <span class="search-symbol">⌕</span>
                <input class="search-input" id="search-input" type="search"
                       placeholder="Что хотите найти?" aria-label="Поиск" autocomplete="off" autofocus>
                <button class="submit-button" type="submit" aria-label="Искать">↗</button>
              </form>
              <div class="hero-hint">Быстрые ответы и энциклопедия внутри <strong>3rad</strong>. Полный веб-поиск — по кнопке.</div>
            </section>

            <section class="results" id="results" hidden>
              <div class="results-head">
                <div>
                  <h2 id="query-title"></h2>
                  <p id="query-subtitle">Результаты из открытых источников</p>
                </div>
                <form class="search-form result-search" id="results-search-form">
                  <input class="search-input" id="results-search-input" type="search"
                         placeholder="Уточнить запрос…" aria-label="Уточнить запрос" autocomplete="off">
                  <button class="submit-button" type="submit" aria-label="Искать">↗</button>
                </form>
                <button class="web-button" id="web-search-results" type="button">Весь интернет ↗</button>
              </div>
              <div class="result-columns">
                <div id="primary-results"></div>
                <aside id="side-results"></aside>
              </div>
              <footer class="result-footer" id="result-footer"></footer>
            </section>
          </main>

          <script>
            (() => {
              const initialQuery = __INITIAL_QUERY__;
              const host = window.chrome && window.chrome.webview;
              const input = document.getElementById('search-input');
              const form = document.getElementById('search-form');
              const hero = document.getElementById('hero');
              const results = document.getElementById('results');
              const primary = document.getElementById('primary-results');
              const side = document.getElementById('side-results');
              const footer = document.getElementById('result-footer');
              let currentQuery = '';
              let activeRequestId = null;

              function send(type, query) {
                if (host) {
                  host.postMessage({ type, query, requestId: activeRequestId });
                }
              }

              function requestSearch(value) {
                const query = String(value || '').trim();
                if (!query) return;
                currentQuery = query;
                input.value = query;
                activeRequestId = (window.crypto && crypto.randomUUID)
                  ? crypto.randomUUID()
                  : String(Date.now()) + '-' + Math.random().toString(16).slice(2);
                hero.hidden = true;
                results.hidden = false;
                document.getElementById('query-title').textContent = query;
                document.getElementById('results-search-input').value = query;
                document.getElementById('query-subtitle').textContent = 'Ищем в быстрых ответах и энциклопедии…';
                primary.replaceChildren();
                side.replaceChildren();
                footer.replaceChildren();
                const loading = document.createElement('div');
                loading.className = 'loading';
                const spinner = document.createElement('span');
                spinner.className = 'spinner';
                const label = document.createElement('span');
                label.textContent = 'Получаем результаты напрямую с источников…';
                loading.append(spinner, label);
                primary.append(loading);
                send('search', query);
              }

              function applyTheme(theme) {
                const root = document.documentElement;
                root.style.colorScheme = theme.colorScheme;
                Object.entries(theme.variables).forEach(([name, value]) => root.style.setProperty(name, value));
              }

              function openWebSearch() {
                if (currentQuery) send('openWebSearch', currentQuery);
                else input.focus();
              }

              function safeUrl(value) {
                try {
                  const parsed = new URL(value);
                  return parsed.protocol === 'https:' || parsed.protocol === 'http:';
                } catch {
                  return false;
                }
              }

              function addSection(parent, label, dot = true) {
                const section = document.createElement('section');
                section.className = 'result-section';
                const heading = document.createElement('h3');
                heading.className = 'section-title';
                if (dot) {
                  const marker = document.createElement('span');
                  marker.className = 'section-dot';
                  heading.append(marker);
                }
                const text = document.createElement('span');
                text.textContent = label;
                heading.append(text);
                section.append(heading);
                parent.append(section);
                return section;
              }

              function addCard(parent, item) {
                if (!item || !item.title || !safeUrl(item.url)) return;
                const anchor = document.createElement('a');
                anchor.className = 'result-card';
                anchor.href = item.url;
                const source = document.createElement('div');
                source.className = 'result-source';
                source.textContent = item.source || 'Источник';
                const title = document.createElement('h4');
                title.className = 'result-title';
                title.textContent = item.title;
                const snippet = document.createElement('p');
                snippet.className = 'result-snippet';
                snippet.textContent = item.snippet || '';
                anchor.append(source, title);
                if (item.snippet) anchor.append(snippet);
                parent.append(anchor);
              }

              function renderResponse(data) {
                if (!data || data.requestId !== activeRequestId || data.type !== 'searchResults') return;
                const result = data.result || {};
                primary.replaceChildren();
                side.replaceChildren();
                footer.replaceChildren();
                let hasResults = false;

                if (result.answerText) {
                  const section = addSection(primary, 'Мгновенный ответ');
                  const card = document.createElement('article');
                  card.className = 'answer-card';
                  const title = document.createElement('h3');
                  title.className = 'answer-title';
                  title.textContent = result.answerTitle || currentQuery;
                  const text = document.createElement('p');
                  text.className = 'answer-text';
                  text.textContent = result.answerText;
                  card.append(title, text);
                  if (result.answerSource) {
                    const source = document.createElement('div');
                    source.className = 'source-line';
                    source.append(document.createTextNode('Источник: '));
                    if (safeUrl(result.answerUrl)) {
                      const link = document.createElement('a');
                      link.href = result.answerUrl;
                      link.textContent = result.answerSource;
                      source.append(link);
                    } else {
                      source.append(document.createTextNode(result.answerSource));
                    }
                    card.append(source);
                  }
                  section.append(card);
                  hasResults = true;
                }

                const wiki = Array.isArray(result.encyclopediaResults) ? result.encyclopediaResults : [];
                if (wiki.length) {
                  const section = addSection(primary, 'Энциклопедия');
                  const list = document.createElement('div');
                  list.className = 'result-list';
                  wiki.forEach(item => addCard(list, item));
                  section.append(list);
                  hasResults = true;
                }

                const related = Array.isArray(result.relatedTopics) ? result.relatedTopics : [];
                if (related.length) {
                  const section = addSection(side, 'Связанные темы');
                  const list = document.createElement('div');
                  list.className = 'result-list';
                  related.forEach(item => addCard(list, item));
                  section.append(list);
                  hasResults = true;
                }

                if (!hasResults) {
                  const empty = document.createElement('div');
                  empty.className = 'empty-card';
                  empty.textContent = 'В быстрых ответах и энциклопедии ничего не нашлось. Откройте полный веб-поиск — там доступна общая выдача по всему интернету.';
                  primary.append(empty);
                }

                const note = document.createElement('span');
                note.textContent = result.usedDuckDuckGo
                  ? 'Мгновенные ответы и связанные темы предоставлены DuckDuckGo; ссылки на исходные материалы указаны рядом.'
                  : 'Энциклопедические материалы предоставлены Wikipedia.';
                footer.append(note);

                if (result.usedDuckDuckGo) {
                  const attribution = document.createElement('a');
                  attribution.href = 'https://duckduckgo.com/?q=' + encodeURIComponent(currentQuery);
                  attribution.style.display = 'inline-flex';
                  attribution.style.alignItems = 'center';
                  attribution.style.gap = '6px';
                  const duckLogo = document.createElement('img');
                  duckLogo.src = 'https://duckduckgo.com/favicon.ico';
                  duckLogo.alt = '';
                  duckLogo.width = 15;
                  duckLogo.height = 15;
                  attribution.append(duckLogo, document.createTextNode('Results from DuckDuckGo'));
                  footer.append(attribution);
                }
                document.getElementById('query-subtitle').textContent =
                  hasResults ? 'Быстрые ответы и проверяемые источники' : 'Внутренние источники не вернули результатов';
              }

              form.addEventListener('submit', event => {
                event.preventDefault();
                requestSearch(input.value);
              });
              document.getElementById('results-search-form').addEventListener('submit', event => {
                event.preventDefault();
                requestSearch(document.getElementById('results-search-input').value);
              });
              document.getElementById('web-search-top').addEventListener('click', openWebSearch);
              document.getElementById('web-search-results').addEventListener('click', openWebSearch);

              if (host) {
                host.addEventListener('message', event => {
                  if (event.data && event.data.type === 'theme') applyTheme(event.data);
                  else renderResponse(event.data);
                });
              }

              if (initialQuery) {
                requestSearch(initialQuery);
              } else {
                send('home', '');
                input.focus();
              }
            })();
          </script>
        </body>
        </html>
        """;


    private readonly SearchService _searchService = new();
    private readonly UpdateService _updateService = new();
    private UpdateManifest? _availableUpdate;
    private bool _isUpdateCheckRunning;
    private bool _isUpdateInstallRunning;
    private string? _brandLogoDataUri;

    private string HomeUrl => NewTabUrl;
    private readonly string _dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "3rad");
    private readonly BrowserSettings _settings;
    private readonly List<BrowserTab> _tabs = new();
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _updateCheckTimer = new() { Interval = TimeSpan.FromHours(6) };
    private CoreWebView2Environment? _environment;
    private BrowserTab? _activeTab;
    private bool _extensionsChecked;
    private IReadOnlyList<string> _extensionStatuses = Array.Empty<string>();

    private string SettingsPath => Path.Combine(_dataRoot, "settings.json");
    private string ProfilePath => Path.Combine(_dataRoot, "Profile");
    private string DownloadsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWindowBackdrop();
    }

    private void ApplyWindowBackdrop()
    {
        if (!WindowBackdrop.TryApply(this, ThemeService.IsDark(_settings.ThemeId), transient: false))
            Background = (Brush)Application.Current.Resources["WindowFallbackBackground"];
    }

    public MainWindow()
    {
        InitializeComponent();
        _settings = BrowserSettings.Load(SettingsPath);
        ThemeService.Apply(_settings.ThemeId);

        Loaded += OnLoaded;
        Closing += (_, _) =>
        {
            _memoryTimer.Stop();
            _updateCheckTimer.Stop();
            _settings.Save(SettingsPath);
        };
        PreviewKeyDown += OnPreviewKeyDown;

        NewTabButton.Click += async (_, _) => await CreateTabAsync(HomeUrl);
        BackButton.Click += (_, _) => NavigateBack();
        ForwardButton.Click += (_, _) => NavigateForward();
        ReloadButton.Click += (_, _) => _activeTab?.View?.CoreWebView2?.Reload();
        AddressBox.KeyDown += OnAddressKeyDown;
        ShieldButton.Click += (_, _) => ToggleTrackingProtection();
        DownloadsButton.Click += (_, _) => OpenDownloads();
        UpdateButton.Click += async (_, _) => await InstallAvailableUpdateAsync();
        MenuButton.Click += (_, _) => OpenMenu();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized
                ? System.Windows.WindowState.Normal
                : System.Windows.WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateWindowControls();
        UpdateWindowControls();

        foreach (var button in new[] { NewTabButton, BackButton, ForwardButton, ReloadButton, ShieldButton, DownloadsButton, UpdateButton, MenuButton })
            AttachButtonMicroAnimation(button);

        _memoryTimer.Tick += async (_, _) => await EvictInactiveTabsAsync();
        _memoryTimer.Start();
        _updateCheckTimer.Tick += async (_, _) =>
            await CheckForUpdatesAsync(force: false, showResult: false);
        UpdateProtectionButton();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataRoot);
            Directory.CreateDirectory(DownloadsPath);

            var options = new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true,
                EnableTrackingPrevention = true,
                Language = "ru-RU",
                // Keep legacy TLS 1.0/1.1 connections disabled while allowing TLS 1.2 and 1.3.
                AdditionalBrowserArguments = "--ssl-version-min=tls1.2"
            };

            _environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: ProfilePath,
                options: options);

            StartupMessage.Visibility = Visibility.Collapsed;
            await CreateTabAsync(HomeUrl);
            _ = CheckForUpdatesAsync(force: false, showResult: false);
            _updateCheckTimer.Start();
        }
        catch (Exception ex)
        {
            StartupMessage.Text = "Не удалось запустить WebView2. Установите Microsoft Edge WebView2 Runtime.\n" + ex.Message;
            MessageBox.Show(this,
                "Для работы 3rad нужен Microsoft Edge WebView2 Runtime.\n\n" + ex.Message,
                "3rad — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CreateTabAsync(string url)
    {
        if (_environment is null)
            return;

        var tab = new BrowserTab(url);
        var title = new TextBlock
        {
            Text = tab.Title,
            MaxWidth = 170,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 5, 0),
            FontSize = 12
        };
        tab.HeaderText = title;

        var selectButton = new Button
        {
            Content = title,
            Tag = tab,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand
        };
        selectButton.Click += async (_, _) => await ActivateTabAsync(tab);

        var closeButton = new Button
        {
            Content = "×",
            Tag = tab,
            Width = 25,
            Height = 25,
            Margin = new Thickness(2, 0, 3, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 16,
            Cursor = Cursors.Hand,
            ToolTip = "Закрыть вкладку"
        };
        closeButton.Click += async (_, _) => await CloseTabAsync(tab);

        var headerContent = new DockPanel();
        DockPanel.SetDock(closeButton, Dock.Right);
        headerContent.Children.Add(closeButton);
        headerContent.Children.Add(selectButton);

        tab.Header = new Border
        {
            Child = headerContent,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Margin = new Thickness(0, 0, 3, 0),
            Padding = new Thickness(2, 0, 1, 0)
        };
        WindowChrome.SetIsHitTestVisibleInChrome(tab.Header, true);
        WindowChrome.SetIsHitTestVisibleInChrome(selectButton, true);
        WindowChrome.SetIsHitTestVisibleInChrome(closeButton, true);

        _tabs.Add(tab);
        TabBar.Children.Add(tab.Header);
        AnimateTabEntrance(tab);
        await ActivateTabAsync(tab);
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        if (_environment is null || !_tabs.Contains(tab))
            return;

        _activeTab = tab;
        tab.LastActiveUtc = DateTime.UtcNow;

        // Keep initialized HwndHost controls in the same visual parent.
        // Re-parenting WebView2 controls between tabs can invalidate their native HWND.
        foreach (var child in BrowserHost.Children)
        {
            if (child is WebView2 inactiveView)
                inactiveView.Visibility = Visibility.Collapsed;
        }

        if (tab.View is null)
        {
            var view = new WebView2
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            tab.View = view;
            BrowserHost.Children.Add(view);

            try
            {
                await view.EnsureCoreWebView2Async(_environment);
                ConfigureWebView(tab, view);
            }
            catch (Exception ex)
            {
                BrowserHost.Children.Remove(view);
                view.Dispose();
                tab.View = null;
                StartupMessage.Text = "Не удалось инициализировать вкладку: " + ex.Message;
                StartupMessage.Visibility = Visibility.Visible;
                return;
            }
        }
        else if (!BrowserHost.Children.Contains(tab.View))
        {
            BrowserHost.Children.Add(tab.View);
        }

        tab.View.Visibility = Visibility.Visible;
        StartupMessage.Visibility = Visibility.Collapsed;
        UpdateSelectedTabHeaders();
        AddressBox.Text = GetAddressText(tab);
        UpdateNavigationButtons();

        if (tab.View?.CoreWebView2 is not null && tab.NeedsRestore)
        {
            tab.NeedsRestore = false;
            NavigateTab(tab, tab.View.CoreWebView2);
        }

        tab.View?.Focus();
    }

    private void ConfigureWebView(BrowserTab tab, WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Profile.DefaultDownloadFolderPath = DownloadsPath;
        core.Profile.PreferredTrackingPreventionLevel = _settings.TrackingProtectionEnabled
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.None;

        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;
        core.Settings.IsWebMessageEnabled = true;

        core.WebMessageReceived += async (_, args) =>
            await HandlePageMessageAsync(tab, view, core, args.WebMessageAsJson);

        core.NavigationStarting += (_, args) =>
        {
            if (_settings.HttpsOnlyEnabled &&
                Uri.TryCreate(args.Uri, UriKind.Absolute, out var navigationUri) &&
                navigationUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                // Cancel the insecure request before navigating to the TLS equivalent.
                // This also applies to redirects because WebView2 raises NavigationStarting for them.
                args.Cancel = true;
                var secureUri = new UriBuilder(navigationUri)
                {
                    Scheme = Uri.UriSchemeHttps,
                    Port = -1
                }.Uri;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_tabs.Contains(tab) && tab.View == view)
                        core.Navigate(secureUri.AbsoluteUri);
                }));
                return;
            }

            if (IsStartPageNavigation(args.Uri))
            {
                tab.Url = NewTabUrl;
                if (_activeTab == tab)
                    AddressBox.Text = GetAddressText(tab);
            }
            else
            {
                tab.SearchCancellation?.Cancel();
                tab.SearchRequestId = null;
                tab.CurrentSearchQuery = null;
                tab.Url = args.Uri;
                if (_activeTab == tab)
                    AddressBox.Text = GetAddressText(tab);
            }
        };

        core.NavigationCompleted += (_, args) =>
        {
            // Reload and Back/Forward replay the HTML built for an earlier theme.
            SendPageTheme(tab);

            if (_activeTab != tab)
                return;

            if (tab.Url == NewTabUrl && IsBlankDocument(core.Source))
            {
                tab.Title = string.IsNullOrWhiteSpace(tab.CurrentSearchQuery)
                    ? "Новая вкладка"
                    : tab.CurrentSearchQuery + " — 3rad";
                if (_activeTab == tab)
                {
                    AddressBox.Text = GetAddressText(tab);
                    Title = "3rad — " + tab.Title;
                }
            }
            else
            {
                tab.Url = core.Source;
                tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? tab.Url : core.DocumentTitle;
                AddressBox.Text = GetAddressText(tab);
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Title = "3rad — не удалось загрузить страницу";
                else
                    Title = $"3rad — {tab.Title}";
            }

            UpdateHeader(tab);
            UpdateNavigationButtons();
        };

        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = tab.Url == NewTabUrl && !string.IsNullOrWhiteSpace(tab.CurrentSearchQuery)
                ? tab.CurrentSearchQuery + " — 3rad"
                : string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Новая вкладка" : core.DocumentTitle;
            UpdateHeader(tab);
            if (_activeTab == tab)
                Title = $"3rad — {tab.Title}";
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrWhiteSpace(args.Uri))
                Dispatcher.BeginInvoke(new Action(async () => await CreateTabAsync(args.Uri)));
        };

        core.DownloadStarting += (_, args) =>
        {
            var fileName = "download";
            if (Uri.TryCreate(args.DownloadOperation.Uri, UriKind.Absolute, out var downloadUri))
                fileName = Path.GetFileName(downloadUri.LocalPath);

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = "download";

            var destination = Path.Combine(DownloadsPath, fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            var index = 1;
            while (File.Exists(destination))
            {
                destination = Path.Combine(DownloadsPath, $"{name} ({index++}){extension}");
            }
            args.ResultFilePath = destination;
        };

        core.ProcessFailed += (_, _) =>
        {
            if (_activeTab == tab)
                Title = "3rad — ошибка процесса страницы";
        };

        if (!_extensionsChecked)
        {
            _extensionsChecked = true;
            _ = InstallExtensionsAsync(core.Profile);
        }

        if (tab.NeedsRestore || string.IsNullOrWhiteSpace(core.Source) || core.Source == "about:blank")
        {
            tab.NeedsRestore = false;
            NavigateTab(tab, core);
        }
        else if (!string.IsNullOrWhiteSpace(tab.Url) && core.Source != tab.Url)
        {
            core.Navigate(tab.Url);
        }

        UpdateProtectionButton();
    }

    private string BuildNewTabHtml(string initialQuery = "")
    {
        var palette = PagePalette.FromTheme(ThemeCatalog.Get(_settings.ThemeId));
        return NewTabHtml
            .Replace("__LOGO_DATA_URI__", GetBrandLogoDataUri())
            .Replace("__INITIAL_QUERY__", JsonSerializer.Serialize(initialQuery))
            .Replace("__COLOR_SCHEME__", palette.ColorScheme)
            .Replace("__THEME_VARIABLES__", palette.ToCss());
    }

    // Restyles an open start page in place, keeping the typed query and loaded results.
    private void SendPageTheme(BrowserTab tab)
    {
        if (tab.Url != NewTabUrl ||
            tab.View?.CoreWebView2 is not { } core ||
            !IsBlankDocument(core.Source))
            return;

        var palette = PagePalette.FromTheme(ThemeCatalog.Get(_settings.ThemeId));
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "theme",
            colorScheme = palette.ColorScheme,
            variables = palette.Variables
        }));
    }

    private string GetBrandLogoDataUri()
    {
        if (_brandLogoDataUri is not null)
            return _brandLogoDataUri;

        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/branding/3rad-icon.png", UriKind.Absolute));
            if (resource is null)
                return _brandLogoDataUri = string.Empty;

            using var stream = resource.Stream;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            _brandLogoDataUri = "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
        }
        catch
        {
            _brandLogoDataUri = string.Empty;
        }

        return _brandLogoDataUri;
    }

    private static bool IsBlankDocument(string? source) =>
        string.IsNullOrWhiteSpace(source) ||
        source.Equals("about:blank", StringComparison.OrdinalIgnoreCase);

    // For NavigateToString content WebView2 reports a data: URI in NavigationStarting (also on
    // reload and history navigation), while CoreWebView2.Source stays about:blank.
    private static bool IsStartPageNavigation(string? uri) =>
        IsBlankDocument(uri) ||
        uri!.StartsWith("data:text/html;", StringComparison.OrdinalIgnoreCase);

    private static string GetAddressText(BrowserTab? tab) =>
        tab is null
            ? string.Empty
            : tab.Url == NewTabUrl
                ? tab.CurrentSearchQuery ?? string.Empty
                : tab.Url;

    private void NavigateTab(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Url == NewTabUrl)
            core.NavigateToString(BuildNewTabHtml(tab.CurrentSearchQuery ?? string.Empty));
        else
            core.Navigate(tab.Url);
    }

    private async Task HandlePageMessageAsync(
        BrowserTab tab,
        WebView2 view,
        CoreWebView2 core,
        string messageJson)
    {
        if (tab.Url != NewTabUrl || tab.View != view || !IsBlankDocument(core.Source))
            return;

        try
        {
            using var message = JsonDocument.Parse(messageJson);
            var root = message.RootElement;
            var type = root.TryGetProperty("type", out var typeNode)
                ? typeNode.GetString()
                : null;
            var query = root.TryGetProperty("query", out var queryNode)
                ? queryNode.GetString()?.Trim()
                : null;

            if (type == "home")
            {
                ResetToStartPage(tab);
                return;
            }

            if (string.IsNullOrWhiteSpace(query) || query.Length > 256)
                return;

            if (type == "openWebSearch")
            {
                tab.SearchCancellation?.Cancel();
                core.Navigate(BuildSearchUrl(query));
                return;
            }

            if (type != "search")
                return;

            var requestId = root.TryGetProperty("requestId", out var idNode)
                ? idNode.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(requestId))
                return;

            tab.SearchCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            tab.SearchCancellation = cancellation;
            tab.SearchRequestId = requestId;
            tab.CurrentSearchQuery = query;
            tab.Title = query + " — 3rad";
            UpdateHeader(tab);

            if (_activeTab == tab)
            {
                AddressBox.Text = query;
                Title = "3rad — " + tab.Title;
            }

            try
            {
                var response = await _searchService.SearchAsync(
                    query,
                    _settings.SearchEngine,
                    cancellation.Token);

                if (cancellation.IsCancellationRequested ||
                    tab.SearchRequestId != requestId ||
                    tab.View != view ||
                    tab.Url != NewTabUrl)
                    return;

                var payload = JsonSerializer.Serialize(
                    new { type = "searchResults", requestId, result = response },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                core.PostWebMessageAsJson(payload);
            }
            catch (OperationCanceledException)
            {
                // A newer query or navigation superseded this request.
            }
            finally
            {
                if (ReferenceEquals(tab.SearchCancellation, cancellation))
                    tab.SearchCancellation = null;
                cancellation.Dispose();
            }
        }
        catch (JsonException)
        {
            // Ignore malformed page messages; web content is not trusted.
        }
    }

    // The start page opened without a query, e.g. via Back or Reload after a search.
    private void ResetToStartPage(BrowserTab tab)
    {
        if (tab.CurrentSearchQuery is null)
            return;

        tab.SearchCancellation?.Cancel();
        tab.SearchRequestId = null;
        tab.CurrentSearchQuery = null;
        tab.Title = "Новая вкладка";
        UpdateHeader(tab);

        if (_activeTab == tab)
        {
            AddressBox.Text = GetAddressText(tab);
            Title = "3rad — " + tab.Title;
        }
    }

    private void NavigateToNewTabSearch(string query)
    {
        if (_activeTab is null || _activeTab.View?.CoreWebView2 is not { } core)
            return;

        _activeTab.SearchCancellation?.Cancel();
        _activeTab.SearchRequestId = null;
        _activeTab.CurrentSearchQuery = query;
        _activeTab.Url = NewTabUrl;
        _activeTab.Title = query + " — 3rad";
        UpdateHeader(_activeTab);
        AddressBox.Text = query;
        core.NavigateToString(BuildNewTabHtml(query));
    }

    private void UpdateWindowControls()
    {
        var maximized = WindowState == System.Windows.WindowState.Maximized;
        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
    }

    private async Task InstallExtensionsAsync(CoreWebView2Profile profile)
    {
        try
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "extensions");
            var installed = Path.Combine(_dataRoot, "Extensions");
            _extensionStatuses = await ExtensionManager.EnsureInstalledAsync(profile, bundled, installed);
        }
        catch (Exception ex)
        {
            _extensionStatuses = new[] { "Ошибка установки расширений: " + ex.Message };
        }
    }

    private async Task NavigateAsync(string input)
    {
        var value = input.Trim();
        if (string.IsNullOrWhiteSpace(value))
            return;

        string? target = null;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            target = absolute.ToString();
        }
        else if (!value.Contains(' ') && value.Contains('.') &&
                 Uri.TryCreate("https://" + value, UriKind.Absolute, out var probableUrl))
        {
            target = probableUrl.ToString();
        }

        if (target is null)
            NavigateToNewTabSearch(value);
        else
        {
            AddressBox.Text = target;
            _activeTab?.SearchCancellation?.Cancel();
            _activeTab?.View?.CoreWebView2?.Navigate(target);
        }

        await Task.CompletedTask;
    }

    private async void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await NavigateAsync(AddressBox.Text);
    }

    private void NavigateBack()
    {
        if (_activeTab?.View?.CoreWebView2?.CanGoBack == true)
            _activeTab.View.CoreWebView2.GoBack();
    }

    private void NavigateForward()
    {
        if (_activeTab?.View?.CoreWebView2?.CanGoForward == true)
            _activeTab.View.CoreWebView2.GoForward();
    }

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _activeTab?.View?.CoreWebView2?.CanGoBack == true;
        ForwardButton.IsEnabled = _activeTab?.View?.CoreWebView2?.CanGoForward == true;
        ReloadButton.IsEnabled = _activeTab?.View?.CoreWebView2 is not null;
    }

    private void UpdateSelectedTabHeaders()
    {
        foreach (var tab in _tabs)
        {
            if (tab.Header is not null)
            {
                tab.Header.Background = (Brush)Application.Current.Resources[
                    tab == _activeTab ? "ActiveTabBackground" : "InactiveTabBackground"];
                tab.Header.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
                tab.Header.BorderThickness = tab == _activeTab
                    ? new Thickness(0, 0, 0, 2)
                    : new Thickness(0);
            }
        }
    }

    private void AttachButtonMicroAnimation(Button button)
    {
        var transform = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = transform;

        button.MouseEnter += (_, _) => AnimateButtonScale(transform, 1.055);
        button.MouseLeave += (_, _) => AnimateButtonScale(transform, 1.0);
    }

    private void AnimateButtonScale(ScaleTransform transform, double value)
    {
        if (!_settings.AnimationsEnabled)
            return;

        var animation = new System.Windows.Media.Animation.DoubleAnimation(
            value, TimeSpan.FromMilliseconds(95))
        {
            EasingFunction = new System.Windows.Media.Animation.QuadraticEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            }
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    private void AnimateTabEntrance(BrowserTab tab)
    {
        if (!_settings.AnimationsEnabled || tab.Header is null)
            return;

        var header = tab.Header;
        header.Opacity = 0;
        header.RenderTransform = new TranslateTransform(0, 5);

        header.BeginAnimation(OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                }
            });

        if (header.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                    {
                        EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                    }
                });
        }
    }

    private void ApplyAppearance()
    {
        ThemeService.Apply(_settings.ThemeId);
        ApplyWindowBackdrop();
        UpdateSelectedTabHeaders();
        UpdateProtectionButton();

        foreach (var tab in _tabs)
            SendPageTheme(tab);
    }

    private void OpenThemeStore()
    {
        var store = new ThemeStoreWindow(_settings.ThemeId, _settings.AnimationsEnabled)
        {
            Owner = this
        };

        if (store.ShowDialog() == true)
        {
            _settings.ThemeId = store.SelectedThemeId;
            _settings.Save(SettingsPath);
            ApplyAppearance();
        }
    }

    private void UpdateHeader(BrowserTab tab)
    {
        if (tab.HeaderText is null)
            return;

        var text = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title;
        tab.HeaderText.Text = text;
        tab.HeaderText.ToolTip = text;
    }

    private async Task CloseTabAsync(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        tab.SearchCancellation?.Cancel();
        tab.SearchRequestId = null;

        if (tab.View is not null)
        {
            if (BrowserHost.Children.Contains(tab.View))
                BrowserHost.Children.Remove(tab.View);
            tab.View.Dispose();
            tab.View = null;
        }

        if (tab.Header is not null)
            TabBar.Children.Remove(tab.Header);
        _tabs.Remove(tab);

        if (_tabs.Count == 0)
        {
            Close();
            return;
        }

        if (_activeTab == tab)
        {
            _activeTab = null;
            var next = _tabs[Math.Min(index, _tabs.Count - 1)];
            await ActivateTabAsync(next);
        }
        else
        {
            UpdateSelectedTabHeaders();
        }
    }

    private async Task EvictInactiveTabsAsync()
    {
        if (!_settings.MemorySaverEnabled)
            return;

        var now = DateTime.UtcNow;
        foreach (var tab in _tabs.ToArray())
        {
            if (tab == _activeTab || tab.View is null)
                continue;

            if ((now - tab.LastActiveUtc).TotalSeconds < _settings.MemorySaverIdleSeconds)
                continue;

            try
            {
                tab.SearchCancellation?.Cancel();
                tab.SearchRequestId = null;
                var viewSource = tab.View.Source?.ToString();
                if (!(tab.Url == NewTabUrl && IsBlankDocument(viewSource)))
                    tab.Url = viewSource ?? tab.Url;

                if (tab.View.CoreWebView2 is not null)
                {
                    var coreSource = tab.View.CoreWebView2.Source;
                    if (!(tab.Url == NewTabUrl && IsBlankDocument(coreSource)))
                    {
                        tab.Title = tab.View.CoreWebView2.DocumentTitle;
                        tab.Url = coreSource;
                    }
                }

                if (BrowserHost.Children.Contains(tab.View))
                    BrowserHost.Children.Remove(tab.View);

                tab.View.Dispose();
                tab.View = null;
                tab.NeedsRestore = true;
                UpdateHeader(tab);
            }
            catch
            {
                // A failed eviction should not affect the active tab or browser session.
            }
        }

        await Task.CompletedTask;
    }

    private string BuildSearchUrl(string query)
    {
        var encoded = Uri.EscapeDataString(query);
        return _settings.SearchEngine switch
        {
            "brave" => "https://search.brave.com/search?q=" + encoded,
            _ => "https://duckduckgo.com/?q=" + encoded
        };
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings, ApplyAppearance) { Owner = this };
        if (window.ShowDialog() == true)
        {
            _settings.Save(SettingsPath);
            ApplySettings();
            ApplyAppearance();
        }
    }

    private void ApplySettings()
    {
        var level = _settings.TrackingProtectionEnabled
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.None;

        foreach (var tab in _tabs)
        {
            var core = tab.View?.CoreWebView2;
            if (core is null)
                continue;

            core.Profile.PreferredTrackingPreventionLevel = level;

            if (_settings.HttpsOnlyEnabled &&
                Uri.TryCreate(core.Source, UriKind.Absolute, out var currentUri) &&
                currentUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                var secureUri = new UriBuilder(currentUri)
                {
                    Scheme = Uri.UriSchemeHttps,
                    Port = -1
                }.Uri;
                core.Navigate(secureUri.AbsoluteUri);
            }
        }

        UpdateProtectionButton();
    }

    private void ToggleTrackingProtection()
    {
        _settings.TrackingProtectionEnabled = !_settings.TrackingProtectionEnabled;
        _settings.Save(SettingsPath);
        ApplySettings();
    }

    private void UpdateProtectionButton()
    {
        ShieldButton.Content = _settings.TrackingProtectionEnabled ? "🛡" : "○";
        ShieldButton.ToolTip = _settings.TrackingProtectionEnabled
            ? "Защита от трекеров включена (Strict)"
            : "Защита от трекеров выключена";
    }

    private void OpenDownloads()
    {
        Directory.CreateDirectory(DownloadsPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = DownloadsPath,
            UseShellExecute = true
        });
    }

    private void SetAvailableUpdate(UpdateManifest? manifest)
    {
        _availableUpdate = manifest;
        UpdateButton.Visibility = manifest is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.IsEnabled = true;
        UpdateButton.Content = "↑";
        UpdateButton.ToolTip = manifest is null
            ? "Обновлений нет"
            : $"Доступно обновление 3rad v{manifest.Version} — нажмите, чтобы установить";
    }

    private async Task CheckForUpdatesAsync(bool force, bool showResult)
    {
        if (_isUpdateCheckRunning)
            return;

        var now = DateTime.UtcNow;
        var checkInterval = TimeSpan.FromHours(6);
        if (!force && now - _settings.LastUpdateCheckUtc < checkInterval)
        {
            if (Version.TryParse(_settings.AvailableUpdateVersion, out var cachedVersion) &&
                !string.IsNullOrWhiteSpace(_settings.AvailableUpdateSha256) &&
                cachedVersion > UpdateService.CurrentVersion)
            {
                SetAvailableUpdate(new UpdateManifest(
                    cachedVersion.ToString(),
                    _settings.AvailableUpdateSha256,
                    "v" + cachedVersion));
            }
            return;
        }

        _isUpdateCheckRunning = true;
        var oldContent = UpdateButton.Content;
        UpdateButton.Content = "…";
        UpdateButton.ToolTip = "Проверяем наличие обновлений…";

        try
        {
            var manifest = await _updateService.CheckForUpdateAsync();
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;

            if (manifest.ParsedVersion > UpdateService.CurrentVersion)
            {
                _settings.AvailableUpdateVersion = manifest.Version;
                _settings.AvailableUpdateSha256 = manifest.Sha256;
                SetAvailableUpdate(manifest);
                if (showResult)
                {
                    var choice = MessageBox.Show(
                        this,
                        $"Доступна новая версия 3rad: v{manifest.Version}.\n\nТекущая версия: v{UpdateService.CurrentVersion}.\n\nСкачать и установить обновление?",
                        "3rad — доступно обновление",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);
                    if (choice == MessageBoxResult.Yes)
                        await InstallAvailableUpdateAsync();
                }
            }
            else
            {
                _settings.AvailableUpdateVersion = null;
                _settings.AvailableUpdateSha256 = null;
                SetAvailableUpdate(null);
                if (showResult)
                {
                    MessageBox.Show(
                        this,
                        $"У вас установлена актуальная версия 3rad (v{UpdateService.CurrentVersion}).",
                        "3rad — обновлений нет",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }

            _settings.Save(SettingsPath);
        }
        catch (Exception ex)
        {
            UpdateButton.Content = oldContent;
            UpdateButton.ToolTip = "Не удалось проверить обновления. Нажмите, чтобы повторить.";
            if (showResult)
            {
                MessageBox.Show(
                    this,
                    "Не удалось проверить наличие обновлений. Проверьте подключение к интернету и попробуйте ещё раз.\n\n" + ex.Message,
                    "3rad — проверка обновлений",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _isUpdateCheckRunning = false;
            if (_availableUpdate is not null)
                SetAvailableUpdate(_availableUpdate);
            else if (UpdateButton.Visibility == Visibility.Collapsed)
                UpdateButton.Content = "↑";
        }
    }

    private async Task InstallAvailableUpdateAsync()
    {
        if (_isUpdateInstallRunning)
            return;

        if (_availableUpdate is null)
        {
            await CheckForUpdatesAsync(force: true, showResult: true);
            return;
        }

        var manifest = _availableUpdate;
        var confirm = MessageBox.Show(
            this,
            $"Будет загружен 3rad v{manifest.Version}.\n\nПосле загрузки браузер закроется и запустится установщик. Он обновит файлы в текущей папке, не удаляя профиль, cookies, историю и настройки.\n\nДля обновления в Program Files Windows запросит подтверждение UAC.\n\nПродолжить?",
            "3rad — обновление",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        _isUpdateInstallRunning = true;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "↓";
        UpdateButton.ToolTip = "Загружаем обновление 3rad…";

        try
        {
            var updateDirectory = Path.Combine(_dataRoot, "Updates");
            var installerPath = Path.Combine(updateDirectory, $"3rad-Setup-{manifest.Version}.exe");
            await _updateService.DownloadAndVerifyInstallerAsync(manifest, installerPath);

            var start = MessageBox.Show(
                this,
                $"3rad v{manifest.Version} загружен и проверен по SHA-256.\n\nСейчас откроется установщик. Браузер закроется, а после установки его можно будет запустить с финального экрана.",
                "3rad — обновление готово",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Information);

            if (start != MessageBoxResult.OK)
                return;

            var process = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (process is null)
                throw new InvalidOperationException("Windows не запустила установщик 3rad.");

            Close();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            MessageBox.Show(
                this,
                "Запуск установщика был отменён в запросе UAC. 3rad не изменён.",
                "3rad — обновление отменено",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "Не удалось загрузить или запустить обновление. Текущая версия 3rad не изменена.\n\n" + ex.Message,
                "3rad — ошибка обновления",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isUpdateInstallRunning = false;
            if (IsLoaded)
            {
                UpdateButton.IsEnabled = true;
                UpdateButton.Content = "↑";
                UpdateButton.ToolTip = _availableUpdate is null
                    ? "Проверить обновления"
                    : $"Доступно обновление 3rad v{_availableUpdate.Version} — нажмите, чтобы установить";
            }
        }
    }

    private void OpenMenu()
    {
        var menu = new ContextMenu();

        var checkUpdates = new MenuItem { Header = "Проверить обновления…" };
        checkUpdates.Click += async (_, _) => await CheckForUpdatesAsync(force: true, showResult: true);
        menu.Items.Add(checkUpdates);

        if (_availableUpdate is not null)
        {
            var installUpdate = new MenuItem
            {
                Header = $"Скачать и установить 3rad v{_availableUpdate.Version}…"
            };
            installUpdate.Click += async (_, _) => await InstallAvailableUpdateAsync();
            menu.Items.Add(installUpdate);
        }

        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = "Настройки…" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        var themes = new MenuItem { Header = "Магазин тем…" };
        themes.Click += (_, _) => OpenThemeStore();
        menu.Items.Add(themes);
        menu.Items.Add(new Separator());

        var tracking = new MenuItem
        {
            Header = "Строгая защита от отслеживания",
            IsCheckable = true,
            IsChecked = _settings.TrackingProtectionEnabled
        };
        tracking.Click += (_, _) => ToggleTrackingProtection();
        menu.Items.Add(tracking);

        var memory = new MenuItem
        {
            Header = $"Выгружать неактивные вкладки ({_settings.MemorySaverIdleSeconds} сек.)",
            IsCheckable = true,
            IsChecked = _settings.MemorySaverEnabled
        };
        memory.Click += (_, _) =>
        {
            _settings.MemorySaverEnabled = memory.IsChecked;
            _settings.Save(SettingsPath);
        };
        menu.Items.Add(memory);

        menu.Items.Add(new Separator());
        var extensions = new MenuItem { Header = "Встроенные расширения…" };
        extensions.Click += (_, _) =>
        {
            var report = _extensionStatuses.Count == 0
                ? "Расширения ещё проверяются или пакеты не были включены в сборку."
                : string.Join(Environment.NewLine, _extensionStatuses);
            MessageBox.Show(this, report, "3rad — расширения", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        menu.Items.Add(extensions);

        var about = new MenuItem { Header = "О 3rad" };
        about.Click += (_, _) => MessageBox.Show(this,
            $"3rad v{UpdateService.CurrentVersion} — лёгкий браузер на Chromium / WebView2.\n\nSponsorBlock · uBlock Origin Lite · Tracking Prevention\n\nОбновления проверяются через GitHub Releases.",
            "О браузере", MessageBoxButton.OK, MessageBoxImage.Information);
        menu.Items.Add(about);

        MenuButton.ContextMenu = menu;
        menu.PlacementTarget = MenuButton;
        menu.IsOpen = true;
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.L:
                    AddressBox.Focus();
                    AddressBox.SelectAll();
                    e.Handled = true;
                    return;
                case Key.T:
                    await CreateTabAsync(HomeUrl);
                    e.Handled = true;
                    return;
                case Key.W:
                    if (_activeTab is not null)
                        await CloseTabAsync(_activeTab);
                    e.Handled = true;
                    return;
                case Key.R:
                    _activeTab?.View?.CoreWebView2?.Reload();
                    e.Handled = true;
                    return;
                case Key.Tab:
                    SwitchTab(Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift) ? -1 : 1);
                    e.Handled = true;
                    return;
                case Key.OemComma:
                    OpenSettings();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.F5)
        {
            _activeTab?.View?.CoreWebView2?.Reload();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && AddressBox.IsFocused)
        {
            AddressBox.Text = GetAddressText(_activeTab);
            BrowserHost.Focus();
        }
        else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            NavigateForward();
            e.Handled = true;
        }
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2 || _activeTab is null)
            return;

        var current = _tabs.IndexOf(_activeTab);
        var next = (current + delta + _tabs.Count) % _tabs.Count;
        _ = ActivateTabAsync(_tabs[next]);
    }
}
